using System.Text.Json;
using System.Threading.Channels;
using Intake.Domain;

namespace Intake.Service;

/// <summary>Feeds the supplied message file into the lanes in arrival order, playing the part of OMS.</summary>
public sealed class MessageFileReader(IntakeLanes lanes, IntakePaths paths) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(paths.Messages, stoppingToken));
        foreach (var element in document.RootElement.EnumerateArray())
        {
            await lanes.EnqueueAsync(element.GetRawText(), stoppingToken);
        }
    }
}

/// <summary>Runs one consumer per lane.</summary>
public sealed class IntakeConsumer(
    IntakeLanes lanes, IntakeProcessor processor, ILogger<IntakeConsumer> logger) : BackgroundService
{
    private const int MaxAttempts = 3;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(lanes.Readers.Select(lane => ConsumeAsync(lane, stoppingToken)));

    private async Task ConsumeAsync(ChannelReader<string> lane, CancellationToken cancellationToken)
    {
        // Leave the caller so that every lane starts, even though SQLite calls block.
        await Task.Yield();

        await foreach (var raw in lane.ReadAllAsync(cancellationToken))
        {
            await HandleAsync(raw, cancellationToken);
        }
    }

    private async Task HandleAsync(string raw, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var result = processor.Process(raw);
                logger.LogInformation(
                    "{MessageId} {OrderId} {Outcome} {Details}",
                    result.MessageId,
                    result.OrderId,
                    result.Outcome,
                    string.Join(", ", result.Reasons.Select(r => r.ToCode()).Concat(result.Errors)));
                return;
            }
            catch (Exception e) when (attempt < MaxAttempts)
            {
                logger.LogWarning(e, "Attempt {Attempt} failed; retrying", attempt);
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), cancellationToken);
            }
            catch (Exception e)
            {
                // One bad message must not stop the lane. A real broker would dead-letter it here.
                logger.LogError(e, "Giving up after {Attempts} attempts: {Raw}", MaxAttempts, raw);
                TryDeadLetter(raw, e);
                return;
            }
        }
    }

    private void TryDeadLetter(string raw, Exception cause)
    {
        try
        {
            processor.DeadLetter(raw, null, [$"Processing failed: {cause.Message}"]);
        }
        catch (Exception e)
        {
            logger.LogCritical(e, "Could not dead-letter message: {Raw}", raw);
        }
    }
}
