using System.Text.Json;
using System.Text.Json.Serialization;

namespace Intake.Domain;

[JsonConverter(typeof(ReasonCodeConverter))]
public enum ReasonCode
{
    StoreShutOff,
    NoOrderCapacity,
    NoItemCapacity,
    CarrierUnavailable,
    PastCutoff,
}

/// <summary>Writes the codes OMS expects, e.g. NO_ORDER_CAPACITY.</summary>
public sealed class ReasonCodeConverter() : JsonStringEnumConverter<ReasonCode>(JsonNamingPolicy.SnakeCaseUpper);

public static class ReasonCodeExtensions
{
    public static string ToCode(this ReasonCode code) => JsonNamingPolicy.SnakeCaseUpper.ConvertName(code.ToString());
}

public sealed record CommittedLoad(int Orders, long Items);

public sealed record Decision(IReadOnlyList<ReasonCode> Reasons)
{
    public bool IsAccepted => Reasons.Count == 0;
}

public static class OrderDecider
{
    /// <summary>Evaluates every dimension, so a rejection names everything OMS must route around.</summary>
    /// <param name="committed">Accepted load for the store and ship date, excluding this order.</param>
    public static Decision Decide(CapacityCatalog catalog, Store store, OrderMessage order, CommittedLoad committed)
    {
        var reasons = new List<ReasonCode>();
        var capacity = CapacityResolver.Resolve(store.Config, order.ShipDate);

        if (capacity.Source == CapacitySource.ShutOff)
        {
            reasons.Add(ReasonCode.StoreShutOff);
        }

        // A shut-off is zero capacity, so both capacity codes are also reported for it.
        if (committed.Orders + 1 > capacity.Limit.MaxOrders)
        {
            reasons.Add(ReasonCode.NoOrderCapacity);
        }

        if (committed.Items + order.ItemCount > capacity.Limit.MaxItems)
        {
            reasons.Add(ReasonCode.NoItemCapacity);
        }

        var carrierExists = catalog.TryGetCarrier(order.Carrier, out var carrier);

        if (!carrierExists || !IsCarrierAvailable(store.Config, carrier!, order.ShipDate))
        {
            reasons.Add(ReasonCode.CarrierUnavailable);
        }

        // Exactly at the cutoff is still on time. An unknown carrier has no cutoff to evaluate.
        if (carrierExists && order.SentAt > PickupDeadlines.For(carrier!, store.TimeZone, order.ShipDate).Cutoff)
        {
            reasons.Add(ReasonCode.PastCutoff);
        }

        return new(reasons);
    }

    public static bool IsCarrierAvailable(StoreConfig store, CarrierConfig carrier, DateOnly date) =>
        store.Carriers.Contains(carrier.CarrierCode) && !carrier.BlackoutDates.Contains(date);
}
