using System.Text.Json;
using System.Threading.Channels;

namespace Intake.Service;

/// <summary>
/// In-memory stand-in for a Service Bus queue with sessions. Messages for one store keep their
/// arrival order; different stores run in parallel. This is for fairness and throughput only:
/// correctness comes from the transaction in <see cref="IntakeProcessor"/>.
/// </summary>
public sealed class IntakeLanes
{
    private readonly Channel<string>[] _lanes =
        [.. Enumerable.Range(0, 4).Select(_ => Channel.CreateBounded<string>(1_000))];

    public IReadOnlyList<ChannelReader<string>> Readers => [.. _lanes.Select(l => l.Reader)];

    public ValueTask EnqueueAsync(string raw, CancellationToken cancellationToken)
    {
        var lane = (uint)StringComparer.Ordinal.GetHashCode(StoreIdOf(raw)) % (uint)_lanes.Length;
        return _lanes[lane].Writer.WriteAsync(raw, cancellationToken);
    }

    private static string StoreIdOf(string raw)
    {
        try
        {
            using var document = JsonDocument.Parse(raw);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("payload", out var payload)
                && payload.ValueKind == JsonValueKind.Object
                && payload.TryGetProperty("storeId", out var storeId)
                    ? storeId.ToString()
                    : "";
        }
        catch (JsonException)
        {
            return ""; // Any lane will do; the processor dead-letters it.
        }
    }
}
