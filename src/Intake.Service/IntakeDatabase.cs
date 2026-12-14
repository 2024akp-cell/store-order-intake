using System.Globalization;
using Intake.Domain;
using Microsoft.Data.Sqlite;

namespace Intake.Service;

/// <summary>Owns the SQLite schema and the committed-load query shared by the processor and the read API.</summary>
public sealed class IntakeDatabase
{
    private readonly string _connectionString;

    public IntakeDatabase(string path)
    {
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = fullPath }.ToString();

        using var connection = Open();
        connection.Execute("""
            PRAGMA journal_mode = WAL;

            -- One row per order: the latest version OMS sent and the decision for it.
            CREATE TABLE IF NOT EXISTS orders (
                order_id   TEXT PRIMARY KEY,
                version    INTEGER NOT NULL,
                store_id   TEXT NOT NULL,
                carrier    TEXT NOT NULL,
                ship_date  TEXT NOT NULL,
                item_count INTEGER NOT NULL,
                items      TEXT NOT NULL,
                sent_at    TEXT NOT NULL,
                accepted   INTEGER NOT NULL,
                reasons    TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_orders_load ON orders (store_id, ship_date) WHERE accepted = 1;

            -- Message ids already handled, so a redelivery has no effect.
            CREATE TABLE IF NOT EXISTS inbox (
                message_id TEXT PRIMARY KEY,
                order_id   TEXT NOT NULL,
                outcome    TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS dead_letters (
                id         INTEGER PRIMARY KEY AUTOINCREMENT,
                message_id TEXT NULL,
                errors     TEXT NOT NULL,
                raw        TEXT NOT NULL
            );

            -- Decision events, written with the decision and published afterwards.
            CREATE TABLE IF NOT EXISTS outbox (
                id        INTEGER PRIMARY KEY AUTOINCREMENT,
                payload   TEXT NOT NULL,
                published INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS ix_outbox_pending ON outbox (id) WHERE published = 0;
            """);
    }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    public CommittedLoad GetCommittedLoad(string storeId, DateOnly date)
    {
        using var connection = Open();
        return GetCommittedLoad(connection, storeId, date);
    }

    /// <summary>Derived from accepted orders, so it cannot drift from the decisions.</summary>
    public static CommittedLoad GetCommittedLoad(
        SqliteConnection connection, string storeId, DateOnly date, string? excludingOrderId = null)
    {
        using var command = connection.Command(
            """
            SELECT COUNT(*), COALESCE(SUM(item_count), 0) FROM orders
            WHERE accepted = 1 AND store_id = $store AND ship_date = $date AND order_id IS NOT $excluded
            """,
            ("$store", storeId), ("$date", ToText(date)), ("$excluded", excludingOrderId));
        using var reader = command.ExecuteReader();
        reader.Read();
        return new(reader.GetInt32(0), reader.GetInt64(1));
    }

    public static string ToText(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

internal static class SqliteExtensions
{
    public static SqliteCommand Command(
        this SqliteConnection connection, string sql, params ReadOnlySpan<(string Name, object? Value)> parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    public static void Execute(
        this SqliteConnection connection, string sql, params ReadOnlySpan<(string Name, object? Value)> parameters)
    {
        using var command = connection.Command(sql, parameters);
        command.ExecuteNonQuery();
    }
}
