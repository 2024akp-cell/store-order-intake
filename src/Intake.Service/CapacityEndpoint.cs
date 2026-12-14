using System.Globalization;
using Intake.Domain;

namespace Intake.Service;

public sealed record CapacityResponse(
    string StoreId,
    DateOnly Date,
    string TimeZone,
    CapacityLimit Capacity,
    CapacitySource Source,
    string? SourceReason,
    CommittedLoad Committed,
    CommittedLoad Remaining,
    IReadOnlyList<CarrierResponse> Carriers);

public sealed record CarrierResponse(
    string CarrierCode, bool Available, DeadlineResponse Cutoff, DeadlineResponse StagingDeadline);

public sealed record DeadlineResponse(DateTimeOffset Local, DateTime Utc)
{
    public static DeadlineResponse From(DateTimeOffset value) => new(value, value.UtcDateTime);
}

public static class CapacityEndpoint
{
    public static void MapCapacity(this IEndpointRouteBuilder app) =>
        app.MapGet("/stores/{storeId}/capacity/{date}", Get);

    private static IResult Get(string storeId, string date, CapacityCatalog catalog, IntakeDatabase database)
    {
        if (!DateOnly.TryParseExact(
            date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var shipDate))
        {
            return Results.Problem("date must be yyyy-MM-dd", statusCode: StatusCodes.Status400BadRequest);
        }

        if (!catalog.TryGetStore(storeId, out var store))
        {
            return Results.Problem($"Unknown store '{storeId}'", statusCode: StatusCodes.Status404NotFound);
        }

        var capacity = CapacityResolver.Resolve(store.Config, shipDate);
        var committed = database.GetCommittedLoad(storeId, shipDate);

        // If capacity is cut after orders were accepted, committed exceeds capacity and remaining is zero.
        var remaining = new CommittedLoad(
            Math.Max(0, capacity.Limit.MaxOrders - committed.Orders),
            Math.Max(0, capacity.Limit.MaxItems - committed.Items));

        return Results.Ok(new CapacityResponse(
            storeId,
            shipDate,
            store.Config.TimeZone,
            capacity.Limit,
            capacity.Source,
            capacity.Reason,
            committed,
            remaining,
            [.. store.Config.Carriers.Select(ToCarrier)]));

        CarrierResponse ToCarrier(string code)
        {
            catalog.TryGetCarrier(code, out var carrier); // Assignments are validated at startup.
            var deadlines = PickupDeadlines.For(carrier!, store.TimeZone, shipDate);
            return new(
                code,
                OrderDecider.IsCarrierAvailable(store.Config, carrier!, shipDate),
                DeadlineResponse.From(deadlines.Cutoff),
                DeadlineResponse.From(deadlines.StagingDeadline));
        }
    }
}
