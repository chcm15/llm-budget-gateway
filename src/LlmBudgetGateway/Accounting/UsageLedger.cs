using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace LlmBudgetGateway.Accounting;

public sealed record UsageEntry(
    string KeyName,
    string Month,
    string Model,
    string Provider,
    long PromptTokens,
    long CompletionTokens,
    long CostMicros,
    bool Estimated,
    DateTimeOffset At);

public sealed record MonthUsage(long CostMicros, long Requests, long PromptTokens, long CompletionTokens);

/// <summary>Usage ledger in SQLite: one row per request, summed by key and month (UTC, "yyyy-MM").</summary>
public sealed class UsageLedger
{
    private const string Schema = """
        PRAGMA journal_mode = WAL;
        CREATE TABLE IF NOT EXISTS usage (
            id                INTEGER PRIMARY KEY AUTOINCREMENT,
            key_name          TEXT    NOT NULL,
            month             TEXT    NOT NULL,
            model             TEXT    NOT NULL,
            provider          TEXT    NOT NULL,
            prompt_tokens     INTEGER NOT NULL,
            completion_tokens INTEGER NOT NULL,
            cost_micros       INTEGER NOT NULL,
            estimated         INTEGER NOT NULL,
            created_at        TEXT    NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_usage_key_month ON usage (key_name, month);
        -- The primary key is what guarantees a single alert per key, month and threshold.
        CREATE TABLE IF NOT EXISTS alerts (
            key_name          TEXT    NOT NULL,
            month             TEXT    NOT NULL,
            threshold_percent INTEGER NOT NULL,
            created_at        TEXT    NOT NULL,
            PRIMARY KEY (key_name, month, threshold_percent)
        );
        """;

    private readonly string _connectionString;

    public UsageLedger(string databasePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString();
    }

    public static string MonthOf(DateTimeOffset instant) =>
        instant.UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public void EnsureCreated()
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var command = Command(connection, Schema);
        command.ExecuteNonQuery();
    }

    public async Task RecordAsync(UsageEntry entry, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = Command(connection, """
            INSERT INTO usage (key_name, month, model, provider, prompt_tokens, completion_tokens, cost_micros, estimated, created_at)
            VALUES ($name, $month, $model, $provider, $prompt, $completion, $cost, $estimated, $at)
            """,
            ("$name", entry.KeyName),
            ("$month", entry.Month),
            ("$model", entry.Model),
            ("$provider", entry.Provider),
            ("$prompt", entry.PromptTokens),
            ("$completion", entry.CompletionTokens),
            ("$cost", entry.CostMicros),
            ("$estimated", entry.Estimated),
            ("$at", entry.At.ToString("O", CultureInfo.InvariantCulture)));
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<MonthUsage> GetMonthAsync(string keyName, string month, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = Command(connection, """
            SELECT COALESCE(SUM(cost_micros), 0), COUNT(*), COALESCE(SUM(prompt_tokens), 0), COALESCE(SUM(completion_tokens), 0)
            FROM usage WHERE key_name = $name AND month = $month
            """,
            ("$name", keyName),
            ("$month", month));
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return new MonthUsage(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3));
    }

    /// <summary>Returns true only for the first call per key, month and threshold, even across restarts.</summary>
    public async Task<bool> TryMarkAlertAsync(string keyName, string month, int thresholdPercent, DateTimeOffset at, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = Command(connection, """
            INSERT OR IGNORE INTO alerts (key_name, month, threshold_percent, created_at)
            VALUES ($name, $month, $threshold, $at)
            """,
            ("$name", keyName),
            ("$month", month),
            ("$threshold", thresholdPercent),
            ("$at", at.ToString("O", CultureInfo.InvariantCulture)));
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<DateTimeOffset?> GetFirstAlertAsync(string keyName, string month, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = Command(connection,
            "SELECT MIN(created_at) FROM alerts WHERE key_name = $name AND month = $month",
            ("$name", keyName),
            ("$month", month));
        return await command.ExecuteScalarAsync(ct) is string value
            ? DateTimeOffset.Parse(value, CultureInfo.InvariantCulture)
            : null;
    }

    public async Task PingAsync(CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = Command(connection, "SELECT 1");
        await command.ExecuteScalarAsync(ct);
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct);
        return connection;
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        return command;
    }
}

public sealed class LedgerHealthCheck(UsageLedger ledger) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try
        {
            await ledger.PingAsync(ct);
            return HealthCheckResult.Healthy("Usage ledger is reachable.");
        }
        catch (SqliteException ex)
        {
            return HealthCheckResult.Unhealthy("Usage ledger is unavailable.", ex);
        }
    }
}
