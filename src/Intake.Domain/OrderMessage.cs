namespace Intake.Domain;

/// <summary>
/// A validated OMS message. Created and updated messages both carry the full order, so they are
/// decided the same way and the message type does not need to survive parsing.
/// </summary>
public sealed record OrderMessage(
    string MessageId,
    string OrderId,
    int Version,
    DateTimeOffset SentAt,
    string StoreId,
    string Carrier,
    DateOnly ShipDate,
    IReadOnlyList<OrderItem> Items)
{
    public long ItemCount => Items.Sum(i => (long)i.Qty);
}

public sealed record OrderItem(string Sku, int Qty);
