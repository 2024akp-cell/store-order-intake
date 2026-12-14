namespace Intake.Service;

/// <summary>Where decision events go. Swap the implementation to publish to Service Bus.</summary>
public interface IDecisionChannel
{
    Task SendAsync(string payload, CancellationToken cancellationToken);
}

/// <summary>Appends one JSON event per line.</summary>
public sealed class FileDecisionChannel(IntakePaths paths) : IDecisionChannel
{
    public Task SendAsync(string payload, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(paths.Decisions)!);
        return File.AppendAllTextAsync(paths.Decisions, payload + "\n", cancellationToken);
    }
}

/// <summary>
/// Sends committed decisions in order. An event is marked only after it is sent, so a crash in
/// between repeats the event (at least once) and never loses it.
/// </summary>
public sealed class OutboxPublisher(
    IntakeDatabase database, IDecisionChannel channel, ILogger<OutboxPublisher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await PublishPendingAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "Publishing failed; will retry");
            }
        }
    }

    public async Task PublishPendingAsync(CancellationToken cancellationToken)
    {
        using var connection = database.Open();
        foreach (var (id, payload) in ReadPending())
        {
            await channel.SendAsync(payload, cancellationToken);
            connection.Execute("UPDATE outbox SET published = 1 WHERE id = $id", ("$id", id));
        }

        List<(long Id, string Payload)> ReadPending()
        {
            using var command = connection.Command(
                "SELECT id, payload FROM outbox WHERE published = 0 ORDER BY id LIMIT 100");
            using var reader = command.ExecuteReader();
            var pending = new List<(long, string)>();
            while (reader.Read())
            {
                pending.Add((reader.GetInt64(0), reader.GetString(1)));
            }

            return pending;
        }
    }
}
