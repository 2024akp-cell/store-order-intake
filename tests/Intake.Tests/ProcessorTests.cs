using System.Text.Json;
using Intake.Domain;
using Intake.Service;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Intake.Tests;

public sealed class ProcessorTests : IDisposable
{
    private static readonly DateOnly Monday = new(2026, 11, 23);

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("intake-tests");
    private readonly IntakeDatabase _database;
    private readonly IntakeProcessor _processor;

    public ProcessorTests()
    {
        _database = new(Path.Combine(_directory.FullName, "test.db"));
        _processor = new(TestData.Catalog, _database);
    }

    public void Dispose()
    {
        using (var connection = _database.Open())
        {
            SqliteConnection.ClearPool(connection);
        }

        _directory.Delete(recursive: true);
    }

    [Fact]
    public void Supplied_messages_produce_the_outcomes_listed_in_the_readme()
    {
        var actual = TestData.SampleMessages()
            .Select(_processor.Process)
            .Select(r => $"{r.MessageId} {r.OrderId} {r.Outcome} {string.Join(",", r.Reasons.Select(c => c.ToCode()))}".Trim());

        Assert.Equal(
            [
                "m-001 O-1001 Accepted",
                "m-001 O-1001 Duplicate",
                "m-003 O-1003 Accepted",
                "m-004 O-1003 Stale",
                "m-005 O-1004 Accepted",
                "m-006 O-1005 Rejected NO_ORDER_CAPACITY",
                "m-007 O-1006 Rejected PAST_CUTOFF",
                "m-008 O-2001 Rejected STORE_SHUT_OFF,NO_ORDER_CAPACITY,NO_ITEM_CAPACITY",
                "m-009 O-2002 Accepted",
                "m-010 O-1007 Rejected CARRIER_UNAVAILABLE",
                "m-011 O-0901 Rejected PAST_CUTOFF",
                "m-012 O-0902 Accepted",
                "m-013 O-2003 Rejected NO_ITEM_CAPACITY",
                "m-014 O-1008 Accepted",
                "m-015 O-9999 Invalid",
                "m-016 O-1009 Rejected NO_ORDER_CAPACITY,NO_ITEM_CAPACITY",
            ],
            actual);
        Assert.Equal(new CommittedLoad(3, 10), Load());
        Assert.Equal(13, Count("outbox"));
        Assert.Equal(1, Count("dead_letters"));
    }

    [Fact]
    public async Task Concurrent_orders_never_exceed_capacity()
    {
        // Override day: 5 orders, 20 items. Two processors stand in for two service instances.
        IntakeProcessor[] instances = [_processor, new(TestData.Catalog, _database)];

        var results = await RunTogether(40, i => instances[i % 2].Process(
            TestData.Message($"m{i}", $"o{i}", qty: 3, shipDate: "2026-11-27")));

        Assert.Equal(5, results.Count(r => r.Outcome == Outcome.Accepted));
        Assert.Equal(35, results.Count(r => r.Outcome == Outcome.Rejected));
        Assert.Equal(new CommittedLoad(5, 15), _database.GetCommittedLoad("101", new(2026, 11, 27)));
    }

    [Fact]
    public async Task Concurrent_deliveries_of_one_message_are_decided_once()
    {
        var results = await RunTogether(20, _ => _processor.Process(TestData.Message("m", "o", qty: 2)));

        Assert.Single(results, r => r.Outcome == Outcome.Accepted);
        Assert.Equal(19, results.Count(r => r.Outcome == Outcome.Duplicate));
        Assert.Equal(new CommittedLoad(1, 2), Load());
        Assert.Equal(1, Count("outbox"));
    }

    [Fact]
    public async Task Concurrent_versions_of_one_order_settle_on_the_newest()
    {
        await RunTogether(10, i => _processor.Process(TestData.Message($"m{i}", "o", version: i + 1, qty: i + 1)));

        Assert.Equal(new CommittedLoad(1, 10), Load());
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    public void Create_and_update_converge_in_either_arrival_order(int first, int second)
    {
        _processor.Process(TestData.Message($"m{first}", "o", version: first, qty: first * 2));
        _processor.Process(TestData.Message($"m{second}", "o", version: second, qty: second * 2));

        Assert.Equal(new CommittedLoad(1, 4), Load());
    }

    [Fact]
    public void Update_replaces_its_own_load_instead_of_adding_to_it()
    {
        _processor.Process(TestData.Message("m1", "o", qty: 10));

        var result = _processor.Process(TestData.Message("m2", "o", version: 2, qty: 12, type: "OrderUpdated"));

        Assert.Equal(Outcome.Accepted, result.Outcome);
        Assert.Equal(new CommittedLoad(1, 12), Load());
    }

    [Fact]
    public void Rejected_update_releases_the_earlier_reservation()
    {
        _processor.Process(TestData.Message("m1", "o", qty: 10));

        var result = _processor.Process(TestData.Message("m2", "o", version: 2, qty: 13, type: "OrderUpdated"));

        Assert.Equal([ReasonCode.NoItemCapacity], result.Reasons);
        Assert.Equal(new CommittedLoad(0, 0), Load());
    }

    [Fact]
    public void Update_that_moves_an_order_moves_its_load()
    {
        _processor.Process(TestData.Message("m1", "o", qty: 2));
        _processor.Process(TestData.Message("m2", "o", version: 2, qty: 2, storeId: "245", shipDate: "2026-11-25"));

        Assert.Equal(new CommittedLoad(0, 0), Load());
        Assert.Equal(new CommittedLoad(1, 2), _database.GetCommittedLoad("245", new(2026, 11, 25)));
    }

    [Fact]
    public async Task Failed_publish_is_retried_and_successful_publish_is_not_repeated()
    {
        _processor.Process(TestData.Message("m1", "o1"));
        _processor.Process(TestData.Message("m2", "o2", qty: 99));
        var channel = new FlakyChannel();
        using var publisher = new OutboxPublisher(_database, channel, NullLogger<OutboxPublisher>.Instance);

        await Assert.ThrowsAsync<IOException>(() => publisher.PublishPendingAsync(default));
        await publisher.PublishPendingAsync(default);
        await publisher.PublishPendingAsync(default);

        var events = channel.Sent.Select(e => JsonDocument.Parse(e).RootElement).ToList();
        Assert.Equal(["o1:v1", "o2:v1"], events.Select(e => e.GetProperty("eventId").GetString()));
        Assert.Equal(["OrderAccepted", "OrderRejected"], events.Select(e => e.GetProperty("eventType").GetString()));
        Assert.Equal("NO_ITEM_CAPACITY", events[1].GetProperty("reasons")[0].GetString());
    }

    private CommittedLoad Load() => _database.GetCommittedLoad("101", Monday);

    private long Count(string table)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table}";
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>Uses real threads and a barrier so that every call starts at the same moment.</summary>
    private static async Task<ProcessingResult[]> RunTogether(int count, Func<int, ProcessingResult> action)
    {
        using var barrier = new Barrier(count);
        return await Task.WhenAll(Enumerable.Range(0, count).Select(i => Task.Factory.StartNew(
            () =>
            {
                barrier.SignalAndWait();
                return action(i);
            },
            TaskCreationOptions.LongRunning)));
    }

    private sealed class FlakyChannel : IDecisionChannel
    {
        private bool _failed;

        public List<string> Sent { get; } = [];

        public Task SendAsync(string payload, CancellationToken cancellationToken)
        {
            if (!_failed)
            {
                _failed = true;
                throw new IOException("Broker unavailable");
            }

            Sent.Add(payload);
            return Task.CompletedTask;
        }
    }
}
