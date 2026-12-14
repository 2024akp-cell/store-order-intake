using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;

namespace Intake.Tests;

/// <summary>Runs the real host: file reader, lanes, processor, outbox publisher and HTTP endpoint.</summary>
public sealed class ServiceFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    private const int ExpectedEvents = 13;

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("intake-service-tests");

    public HttpClient Client { get; private set; } = null!;

    public IReadOnlyList<JsonElement> Events { get; private set; } = [];

    protected override void ConfigureWebHost(IWebHostBuilder builder) => builder
        .UseSetting("Intake:Database", Path.Combine(_directory.FullName, "intake.db"))
        .UseSetting("Intake:Decisions", DecisionsPath);

    private string DecisionsPath => Path.Combine(_directory.FullName, "decisions.jsonl");

    public async Task InitializeAsync()
    {
        Client = CreateClient();

        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (Events.Count < ExpectedEvents && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
            Events = await ReadEventsAsync();
        }
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        SqliteConnection.ClearAllPools();
        _directory.Delete(recursive: true);
    }

    private async Task<IReadOnlyList<JsonElement>> ReadEventsAsync()
    {
        if (!File.Exists(DecisionsPath))
        {
            return [];
        }

        // The publisher may be appending, so share the file and ignore an unfinished last line.
        await using var stream = new FileStream(
            DecisionsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        var text = await reader.ReadToEndAsync();
        return [.. text[..(text.LastIndexOf('\n') + 1)]
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonSerializer.Deserialize<JsonElement>(line))];
    }
}

public sealed class ServiceTests(ServiceFixture service) : IClassFixture<ServiceFixture>
{
    [Fact]
    public void Host_publishes_one_event_per_decision()
    {
        Assert.Equal(13, service.Events.Count);
        Assert.Equal(13, service.Events.Select(e => e.GetProperty("eventId").GetString()).Distinct().Count());
        Assert.Equal(6, service.Events.Count(e => e.GetProperty("eventType").GetString() == "OrderAccepted"));
    }

    [Fact]
    public async Task Capacity_reports_load_and_deadlines_in_local_time_and_utc()
    {
        await AssertResponse("/stores/101/capacity/2026-11-23", """
            {
              "storeId": "101",
              "date": "2026-11-23",
              "timeZone": "America/Detroit",
              "capacity": { "maxOrders": 3, "maxItems": 12 },
              "source": "base",
              "sourceReason": null,
              "committed": { "orders": 3, "items": 10 },
              "remaining": { "orders": 0, "items": 2 },
              "carriers": [
                {
                  "carrierCode": "PARCEL",
                  "available": true,
                  "cutoff": { "local": "2026-11-23T11:00:00-05:00", "utc": "2026-11-23T16:00:00Z" },
                  "stagingDeadline": { "local": "2026-11-23T11:30:00-05:00", "utc": "2026-11-23T16:30:00Z" }
                },
                {
                  "carrierCode": "LASTMILE",
                  "available": true,
                  "cutoff": { "local": "2026-11-23T14:00:00-05:00", "utc": "2026-11-23T19:00:00Z" },
                  "stagingDeadline": { "local": "2026-11-23T15:30:00-05:00", "utc": "2026-11-23T20:30:00Z" }
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData("/stores/245/capacity/2026-11-24", "shutOff", "Ice storm")]
    [InlineData("/stores/101/capacity/2026-11-27", "override", "Black Friday staffing")]
    public async Task Capacity_names_its_source(string url, string source, string reason)
    {
        var body = JsonSerializer.Deserialize<JsonElement>(await service.Client.GetStringAsync(url));

        Assert.Equal(source, body.GetProperty("source").GetString());
        Assert.Equal(reason, body.GetProperty("sourceReason").GetString());
    }

    [Theory]
    [InlineData("/stores/999/capacity/2026-11-23", HttpStatusCode.NotFound)]
    [InlineData("/stores/101/capacity/11-23-2026", HttpStatusCode.BadRequest)]
    [InlineData("/stores/101/capacity/2026-02-30", HttpStatusCode.BadRequest)]
    public async Task Bad_requests_get_a_clear_status(string url, HttpStatusCode expected)
    {
        var response = await service.Client.GetAsync(url);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    private async Task AssertResponse(string url, string expectedJson)
    {
        var actual = JsonSerializer.Deserialize<JsonElement>(await service.Client.GetStringAsync(url));
        var expected = JsonSerializer.Deserialize<JsonElement>(expectedJson);

        Assert.True(JsonElement.DeepEquals(expected, actual), actual.ToString());
    }
}
