namespace Intake.Domain;

// Shapes of data/capacity-config.json.

public sealed record CapacityConfig(IReadOnlyList<StoreConfig> Stores, IReadOnlyList<CarrierConfig> Carriers);

public sealed record StoreConfig(
    string StoreId,
    string TimeZone,
    IReadOnlyList<string> Carriers,
    IReadOnlyList<BaseSchedule> BaseSchedules,
    IReadOnlyList<CapacityOverride> Overrides,
    IReadOnlyList<ShutOff> ShutOffs);

public sealed record BaseSchedule(DateOnly EffectiveFrom, IReadOnlyDictionary<DayOfWeek, CapacityLimit> Days);

public sealed record CapacityLimit(int MaxOrders, int MaxItems)
{
    public static readonly CapacityLimit Zero = new(0, 0);
}

public sealed record CapacityOverride(DateOnly Date, int MaxOrders, int MaxItems, string? Reason = null);

public sealed record ShutOff(DateOnly Date, string? Reason = null);

public sealed record CarrierConfig(
    string CarrierCode,
    PickupWindow PickupWindow,
    int FulfillmentBufferMinutes,
    int StagingBufferMinutes,
    IReadOnlyList<DateOnly> BlackoutDates);

public sealed record PickupWindow(TimeOnly Start, TimeOnly End);
