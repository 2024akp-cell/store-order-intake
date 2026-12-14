using System.Text.Json;
using Intake.Domain;
using Microsoft.Data.Sqlite;

namespace Intake.Service;

public enum Outcome
{
    Accepted,
    Rejected,

    /// <summary>This message id was already handled.</summary>
    Duplicate,

    /// <summary>The same or a newer version of the order was already decided.</summary>
    Stale,

    /// <summary>Cannot be decided; stored as a dead letter.</summary>
    Invalid,
}

public sealed record ProcessingResult(
    Outcome Outcome, string? MessageId, string? OrderId, IReadOnlyList<ReasonCode> Reasons, IReadOnlyList<string> Errors);

/// <summary>The message OMS receives. EventId is stable, so a repeated publish can be ignored.</summary>
public sealed record DecisionEvent(
    string EventId,
    string EventType,
    string OrderId,
    int Version,
    string StoreId,
    string Carrier,
    DateOnly ShipDate,
    IReadOnlyList<ReasonCode> Reasons);

/// <summary>
/// Handles one message in one database transaction. Safe to call from any number of threads or
/// processes: BEGIN IMMEDIATE takes the write lock before the committed load is read, so two
/// orders can never both take the last slot.
/// </summary>
public sealed class IntakeProcessor(CapacityCatalog catalog, IntakeDatabase database)
{
    public ProcessingResult Process(string raw)
    {
        var parsed = MessageParser.Parse(raw, catalog);
        if (parsed.Message is not { } message)
        {
            // Not recorded in the inbox: after a fix, the same message can be replayed.
            DeadLetter(raw, parsed.MessageId, parsed.Errors);
            return new(Outcome.Invalid, parsed.MessageId, parsed.OrderId, [], parsed.Errors);
        }

        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);

        if (Exists(connection, "SELECT 1 FROM inbox WHERE message_id = $id", ("$id", message.MessageId)))
        {
            return Result(Outcome.Duplicate);
        }

        if (Exists(
            connection,
            "SELECT 1 FROM orders WHERE order_id = $id AND version >= $version",
            ("$id", message.OrderId), ("$version", message.Version)))
        {
            SaveInbox(connection, message, Outcome.Stale);
            transaction.Commit();
            return Result(Outcome.Stale);
        }

        // Excluding this order means an update is judged as a replacement, not as extra load.
        var committed = IntakeDatabase.GetCommittedLoad(
            connection, message.StoreId, message.ShipDate, excludingOrderId: message.OrderId);
        var decision = OrderDecider.Decide(catalog, parsed.Store!, message, committed);
        var outcome = decision.IsAccepted ? Outcome.Accepted : Outcome.Rejected;

        SaveOrder(connection, message, decision);
        SaveInbox(connection, message, outcome);
        SaveEvent(connection, message, decision);
        transaction.Commit();
        return Result(outcome, decision.Reasons);

        ProcessingResult Result(Outcome result, IReadOnlyList<ReasonCode>? reasons = null) =>
            new(result, message.MessageId, message.OrderId, reasons ?? [], []);
    }

    public void DeadLetter(string raw, string? messageId, IReadOnlyList<string> errors)
    {
        using var connection = database.Open();
        connection.Execute(
            "INSERT INTO dead_letters (message_id, errors, raw) VALUES ($id, $errors, $raw)",
            ("$id", messageId), ("$errors", string.Join("; ", errors)), ("$raw", raw));
    }

    private static bool Exists(
        SqliteConnection connection, string sql, params ReadOnlySpan<(string Name, object? Value)> parameters)
    {
        using var command = connection.Command(sql, parameters);
        return command.ExecuteScalar() is not null;
    }

    private static void SaveOrder(SqliteConnection connection, OrderMessage message, Decision decision) =>
        connection.Execute(
            """
            INSERT INTO orders
                (order_id, version, store_id, carrier, ship_date, item_count, items, sent_at, accepted, reasons)
            VALUES ($order, $version, $store, $carrier, $date, $count, $items, $sentAt, $accepted, $reasons)
            ON CONFLICT (order_id) DO UPDATE SET
                version = excluded.version, store_id = excluded.store_id, carrier = excluded.carrier,
                ship_date = excluded.ship_date, item_count = excluded.item_count, items = excluded.items,
                sent_at = excluded.sent_at, accepted = excluded.accepted, reasons = excluded.reasons
            """,
            ("$order", message.OrderId),
            ("$version", message.Version),
            ("$store", message.StoreId),
            ("$carrier", message.Carrier),
            ("$date", IntakeDatabase.ToText(message.ShipDate)),
            ("$count", message.ItemCount),
            ("$items", JsonSerializer.Serialize(message.Items, JsonSerializerOptions.Web)),
            ("$sentAt", message.SentAt.ToString("O")),
            ("$accepted", decision.IsAccepted),
            ("$reasons", string.Join(",", decision.Reasons.Select(r => r.ToCode()))));

    private static void SaveInbox(SqliteConnection connection, OrderMessage message, Outcome outcome) =>
        connection.Execute(
            "INSERT INTO inbox (message_id, order_id, outcome) VALUES ($id, $order, $outcome)",
            ("$id", message.MessageId), ("$order", message.OrderId), ("$outcome", outcome.ToString()));

    private static void SaveEvent(SqliteConnection connection, OrderMessage message, Decision decision)
    {
        var decisionEvent = new DecisionEvent(
            $"{message.OrderId}:v{message.Version}",
            decision.IsAccepted ? "OrderAccepted" : "OrderRejected",
            message.OrderId,
            message.Version,
            message.StoreId,
            message.Carrier,
            message.ShipDate,
            decision.Reasons);

        connection.Execute(
            "INSERT INTO outbox (payload) VALUES ($payload)",
            ("$payload", JsonSerializer.Serialize(decisionEvent, JsonSerializerOptions.Web)));
    }
}
