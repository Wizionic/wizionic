using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;

namespace App.Maui.Services;

/// <summary>
/// Connection factory shared by every local SQLite file.
///
/// Defaults are tuned for a local-first desktop app with frequent small writes:
/// <list type="bullet">
/// <item>WAL — reads do not block on a write and a write no longer needs the rollback
/// journal's fsync pair, which is what turned a one-row save into a multi-IO stall.</item>
/// <item>synchronous=NORMAL — the SQLite recommendation for WAL. Durable across app crashes;
/// a power cut can lose the last transaction (acceptable for a local cache of encrypted data).</item>
/// <item>busy_timeout — a background writer waits instead of failing immediately with
/// "database is locked" (the default timeout is zero).</item>
/// </list>
/// </summary>
internal static class MauiSqlite
{
    private static readonly ConcurrentDictionary<string, byte> JournalModePrepared =
        new(StringComparer.OrdinalIgnoreCase);

    public static string ConnectionString(string dataSource) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = dataSource,
            Pooling = true
        }.ToString();

    public static async Task<SqliteConnection> OpenAsync(string connectionString, CancellationToken ct = default)
    {
        var conn = new SqliteConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        try
        {
            ApplyPragmas(conn, connectionString);
            return conn;
        }
        catch
        {
            await conn.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Runs a store operation on the thread pool. Microsoft.Data.Sqlite's *Async methods are
    /// synchronous (SQLite has no async I/O), so without this a save's JSON/AES/SQLite work runs
    /// on the Blazor dispatcher thread and the window stops pumping messages.
    /// </summary>
    public static Task<T> OffUiThreadAsync<T>(Func<Task<T>> work) => Task.Run(work);

    public static Task OffUiThreadAsync(Func<Task> work) => Task.Run(work);

    private static void ApplyPragmas(SqliteConnection conn, string connectionString)
    {
        var dataSource = new SqliteConnectionStringBuilder(connectionString).DataSource;
        if (JournalModePrepared.TryAdd(dataSource, 0))
        {
            // Persistent per database file: only the first open has to switch it.
            try
            {
                Execute(conn, "PRAGMA journal_mode=WAL;");
            }
            catch
            {
                // Another process (second instance, or a locked file) can refuse the switch.
                // Keep running in the current mode and retry on the next open.
                JournalModePrepared.TryRemove(dataSource, out _);
            }
        }

        Execute(conn, "PRAGMA synchronous=NORMAL;");
        Execute(conn, "PRAGMA busy_timeout=5000;");
        Execute(conn, "PRAGMA temp_store=MEMORY;");
    }

    private static void Execute(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
