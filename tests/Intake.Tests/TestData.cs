using System.Text.Json;
using Intake.Domain;

namespace Intake.Tests;

internal static class TestData
{
    public static string ConfigPath => Path.Combine(AppContext.BaseDirectory, "data", "capacity-config.json");

    public static string MessagesPath => Path.Combine(AppContext.BaseDirectory, "data", "order-messages.json");

    public static CapacityCatalog Catalog { get; } = CapacityCatalog.Parse(File.ReadAllText(ConfigPath));

    public static Store Store(string storeId) =>
        Catalog.TryGetStore(storeId, out var store) ? store : throw new ArgumentException(storeId);

    public static IReadOnlyList<string> SampleMessages()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(MessagesPath));
        return [.. document.RootElement.EnumerateArray().Select(e => e.GetRawText())];
    }

    /// <summary>Defaults to a valid order for store 101 on an ordinary Monday (3 orders, 12 items).</summary>
    public static string Message(
        string messageId,
        string orderId,
        int version = 1,
        int qty = 1,
        string storeId = "101",
        string carrier = "PARCEL",
        string shipDate = "2026-11-23",
        string sentAt = "2026-11-22T14:00:00Z",
        string type = "OrderCreated") =>
        JsonSerializer.Serialize(new
        {
            messageId,
            type,
            orderId,
            version,
            sentAt,
            payload = new { storeId, carrier, shipDate, items = new[] { new { sku = "sku-1", qty } } },
        });
}
