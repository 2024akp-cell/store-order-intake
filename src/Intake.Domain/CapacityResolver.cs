namespace Intake.Domain;

public enum CapacitySource
{
    /// <summary>No base schedule covers the date; capacity is zero.</summary>
    None,
    Base,
    Override,
    ShutOff,
}

public sealed record ResolvedCapacity(CapacityLimit Limit, CapacitySource Source, string? Reason = null);

public static class CapacityResolver
{
    /// <summary>Precedence: shut-off, then date override, then the latest base schedule in effect.</summary>
    public static ResolvedCapacity Resolve(StoreConfig store, DateOnly date)
    {
        if (store.ShutOffs.FirstOrDefault(s => s.Date == date) is { } shutOff)
        {
            return new(CapacityLimit.Zero, CapacitySource.ShutOff, shutOff.Reason);
        }

        if (store.Overrides.FirstOrDefault(o => o.Date == date) is { } dateOverride)
        {
            return new(new(dateOverride.MaxOrders, dateOverride.MaxItems), CapacitySource.Override, dateOverride.Reason);
        }

        var schedule = store.BaseSchedules.Where(s => s.EffectiveFrom <= date).MaxBy(s => s.EffectiveFrom);

        return schedule is not null && schedule.Days.TryGetValue(date.DayOfWeek, out var limit)
            ? new(limit, CapacitySource.Base)
            : new(CapacityLimit.Zero, CapacitySource.None, "No base schedule covers this date");
    }
}
