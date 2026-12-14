namespace Intake.Domain;

/// <summary>Order cutoff and staging deadline. Each value carries the store's UTC offset at that moment.</summary>
public sealed record PickupDeadlines(DateTimeOffset Cutoff, DateTimeOffset StagingDeadline)
{
    public static PickupDeadlines For(CarrierConfig carrier, TimeZoneInfo timeZone, DateOnly shipDate)
    {
        var pickupStart = shipDate.ToDateTime(carrier.PickupWindow.Start);

        return new(
            ToStoreTime(pickupStart.AddMinutes(-carrier.FulfillmentBufferMinutes), timeZone),
            ToStoreTime(pickupStart.AddMinutes(-carrier.StagingBufferMinutes), timeZone));
    }

    private static DateTimeOffset ToStoreTime(DateTime local, TimeZoneInfo timeZone)
    {
        // A wall-clock time skipped by the spring DST change does not exist; move to the hour after the gap.
        if (timeZone.IsInvalidTime(local))
        {
            local = local.AddHours(1);
        }

        return new(local, timeZone.GetUtcOffset(local));
    }
}
