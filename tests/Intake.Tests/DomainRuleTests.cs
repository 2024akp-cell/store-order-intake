using System.Globalization;
using Intake.Domain;

namespace Intake.Tests;

public class DomainRuleTests
{
    private static readonly CommittedLoad NoLoad = new(0, 0);

    [Theory]
    [InlineData("101", "2026-11-23", 3, 12, CapacitySource.Base)]
    [InlineData("101", "2026-11-22", 0, 0, CapacitySource.Base)]       // Sunday: closed by schedule, not shut off
    [InlineData("101", "2026-11-27", 5, 20, CapacitySource.Override)]
    [InlineData("245", "2026-11-24", 0, 0, CapacitySource.ShutOff)]    // an override exists for the same date
    [InlineData("245", "2026-11-28", 10, 40, CapacitySource.Base)]     // last open day of the old schedule
    [InlineData("245", "2026-11-30", 4, 10, CapacitySource.Base)]      // first day of the new schedule
    [InlineData("101", "2026-01-04", 0, 0, CapacitySource.None)]       // before any schedule
    public void Capacity_resolves_by_precedence(
        string storeId, string date, int maxOrders, int maxItems, CapacitySource source)
    {
        var capacity = CapacityResolver.Resolve(TestData.Store(storeId).Config, Date(date));

        Assert.Equal(new CapacityLimit(maxOrders, maxItems), capacity.Limit);
        Assert.Equal(source, capacity.Source);
    }

    [Theory]
    [InlineData("101", "PARCEL", "2026-10-30", "2026-10-30T15:00:00Z", "2026-10-30T15:30:00Z")]   // Detroit, daylight time
    [InlineData("101", "PARCEL", "2026-11-02", "2026-11-02T16:00:00Z", "2026-11-02T16:30:00Z")]   // Detroit, standard time
    [InlineData("245", "PARCEL", "2026-11-25", "2026-11-25T17:00:00Z", "2026-11-25T17:30:00Z")]   // Chicago
    [InlineData("101", "LASTMILE", "2026-11-23", "2026-11-23T19:00:00Z", "2026-11-23T20:30:00Z")]
    public void Deadlines_use_store_local_time_on_the_ship_date(
        string storeId, string carrierCode, string date, string cutoffUtc, string stagingUtc)
    {
        Assert.True(TestData.Catalog.TryGetCarrier(carrierCode, out var carrier));

        var deadlines = PickupDeadlines.For(carrier, TestData.Store(storeId).TimeZone, Date(date));

        Assert.Equal(Instant(cutoffUtc), deadlines.Cutoff);
        Assert.Equal(Instant(stagingUtc), deadlines.StagingDeadline);
    }

    [Theory]
    [InlineData("2026-11-23T16:00:00Z", true)]
    [InlineData("2026-11-23T16:00:01Z", false)]
    [InlineData("2026-11-23T11:00:00-05:00", true)]
    public void Order_sent_exactly_at_cutoff_is_on_time(string sentAt, bool accepted)
    {
        var decision = Decide(TestData.Message("m", "o", sentAt: sentAt), NoLoad);

        Assert.Equal(accepted, decision.IsAccepted);
        Assert.Equal(accepted ? [] : [ReasonCode.PastCutoff], decision.Reasons);
    }

    [Theory]
    [InlineData(2, 11, 1, "")]
    [InlineData(3, 3, 1, "NO_ORDER_CAPACITY")]
    [InlineData(1, 11, 2, "NO_ITEM_CAPACITY")]
    [InlineData(3, 12, 1, "NO_ORDER_CAPACITY,NO_ITEM_CAPACITY")]
    public void Order_and_item_limits_are_independent_and_inclusive(int orders, int items, int qty, string expected)
    {
        var decision = Decide(TestData.Message("m", "o", qty: qty), new(orders, items));

        Assert.Equal(expected, string.Join(",", decision.Reasons.Select(r => r.ToCode())));
    }

    [Fact]
    public void Rejection_lists_every_failing_dimension()
    {
        // LASTMILE is not assigned to store 245, which is shut off, and the order is sent the day after.
        var decision = Decide(
            TestData.Message(
                "m", "o", storeId: "245", carrier: "LASTMILE", shipDate: "2026-11-24", sentAt: "2026-11-25T12:00:00Z"),
            NoLoad);

        Assert.Equal(
            [
                ReasonCode.StoreShutOff, ReasonCode.NoOrderCapacity, ReasonCode.NoItemCapacity,
                ReasonCode.CarrierUnavailable, ReasonCode.PastCutoff,
            ],
            decision.Reasons);
    }

    [Theory]
    [InlineData("PARCEL", "2026-11-26")]    // blackout
    [InlineData("DRONE", "2026-11-23")]     // not in the configuration at all
    public void Unusable_carrier_is_a_rejection_not_an_invalid_message(string carrier, string shipDate)
    {
        var decision = Decide(TestData.Message("m", "o", carrier: carrier, shipDate: shipDate), NoLoad);

        Assert.Equal([ReasonCode.CarrierUnavailable], decision.Reasons);
    }

    [Fact]
    public void Parser_reports_every_error()
    {
        var result = MessageParser.Parse(TestData.Message("m", "o", storeId: "999", qty: 0), TestData.Catalog);

        Assert.Null(result.Message);
        Assert.Equal("m", result.MessageId);
        Assert.Equal(["Unknown store '999'", "qty must be 1 or greater (sku 'sku-1')"], result.Errors);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"messageId":"m","version":"two"}""")]
    public void Parser_never_throws_on_garbage(string raw)
    {
        var result = MessageParser.Parse(raw, TestData.Catalog);

        Assert.Null(result.Message);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void Time_without_an_offset_is_invalid_rather_than_server_local()
    {
        var result = MessageParser.Parse(TestData.Message("m", "o", sentAt: "2026-11-22T14:00:00"), TestData.Catalog);

        Assert.Equal(["sentAt must be an ISO 8601 time with a UTC offset"], result.Errors);
    }

    private static Decision Decide(string raw, CommittedLoad committed)
    {
        var parsed = MessageParser.Parse(raw, TestData.Catalog);
        Assert.Empty(parsed.Errors);
        return OrderDecider.Decide(TestData.Catalog, parsed.Store!, parsed.Message!, committed);
    }

    private static DateOnly Date(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateTimeOffset Instant(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);
}
