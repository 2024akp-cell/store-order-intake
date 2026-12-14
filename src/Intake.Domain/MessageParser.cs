using System.Globalization;
using System.Text.Json;

namespace Intake.Domain;

/// <summary>Either a valid message and its store, or every reason the message cannot be processed.</summary>
public sealed record ParseResult(
    string? MessageId, string? OrderId, OrderMessage? Message, Store? Store, IReadOnlyList<string> Errors);

public static class MessageParser
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private sealed record Envelope(
        string? MessageId, string? Type, string? OrderId, int? Version, string? SentAt, Payload? Payload);

    private sealed record Payload(string? StoreId, string? Carrier, string? ShipDate, List<Item?>? Items);

    private sealed record Item(string? Sku, int? Qty);

    public static ParseResult Parse(string raw, CapacityCatalog catalog)
    {
        Envelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<Envelope>(raw, JsonOptions);
        }
        catch (JsonException e)
        {
            return new(null, null, null, null, [$"Malformed JSON: {e.Message}"]);
        }

        if (envelope is null)
        {
            return new(null, null, null, null, ["Message is null"]);
        }

        var errors = new List<string>();
        var payload = envelope.Payload;

        Require(envelope.MessageId, "messageId");
        Require(envelope.OrderId, "orderId");

        if (envelope.Type is not ("OrderCreated" or "OrderUpdated"))
        {
            errors.Add($"Unsupported type '{envelope.Type}'");
        }

        if (envelope.Version is null or < 1)
        {
            errors.Add("version must be 1 or greater");
        }

        if (!TryParseInstant(envelope.SentAt, out var sentAt))
        {
            errors.Add("sentAt must be an ISO 8601 time with a UTC offset");
        }

        Store? store = null;
        if (Require(payload?.StoreId, "storeId") && !catalog.TryGetStore(payload!.StoreId!, out store))
        {
            errors.Add($"Unknown store '{payload.StoreId}'");
        }

        Require(payload?.Carrier, "carrier");

        if (!DateOnly.TryParseExact(
            payload?.ShipDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var shipDate))
        {
            errors.Add("shipDate must be yyyy-MM-dd");
        }

        if (payload?.Items is not { Count: > 0 })
        {
            errors.Add("items must not be empty");
        }
        else
        {
            foreach (var item in payload.Items)
            {
                if (string.IsNullOrWhiteSpace(item?.Sku))
                {
                    errors.Add("item sku is required");
                }

                if (item?.Qty is null or < 1)
                {
                    errors.Add($"qty must be 1 or greater (sku '{item?.Sku}')");
                }
            }
        }

        if (errors.Count > 0)
        {
            return new(envelope.MessageId, envelope.OrderId, null, null, errors);
        }

        var message = new OrderMessage(
            envelope.MessageId!,
            envelope.OrderId!,
            envelope.Version!.Value,
            sentAt,
            payload!.StoreId!,
            payload.Carrier!,
            shipDate,
            [.. payload.Items!.Select(i => new OrderItem(i!.Sku!, i.Qty!.Value))]);

        return new(message.MessageId, message.OrderId, message, store, []);

        bool Require(string? value, string name)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return true;
            }

            errors.Add($"{name} is required");
            return false;
        }
    }

    // Without an offset .NET assumes the server's own time zone, which would silently move the cutoff.
    private static bool TryParseInstant(string? text, out DateTimeOffset value)
    {
        value = default;
        return text is not null
            && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var probe)
            && probe.Kind != DateTimeKind.Unspecified
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    }
}
