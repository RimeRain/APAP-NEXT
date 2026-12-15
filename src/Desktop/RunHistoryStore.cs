using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;

namespace ApapNext.Desktop;

public sealed record RunHistoryRow(long Id, string PluginId, string StartedUtc, string? EndedUtc, string Outcome, string? Notes);

public sealed class RunHistoryStore
{
    private readonly string _connString;

    public RunHistoryStore(string dbPath)
    {
        var dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        _connString = $"Data Source={dbPath}";
        EnsureSchema();
    }

    private void EnsureSchema()
    {
        using var conn = new SqliteConnection(_connString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS run_history (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                plugin_id TEXT NOT NULL,
                started_utc TEXT NOT NULL,
                ended_utc TEXT,
                outcome TEXT NOT NULL,
                notes TEXT
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public long RecordStart(string pluginId)
    {
        using var conn = new SqliteConnection(_connString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO run_history (plugin_id, started_utc, outcome) VALUES ($p, $s, 'Running'); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$p", pluginId);
        cmd.Parameters.AddWithValue("$s", DateTimeOffset.UtcNow.ToString("O"));
        return (long)(cmd.ExecuteScalar() ?? 0L);
    }

    public void RecordEnd(long id, string outcome, string? notes = null)
    {
        if (id <= 0) return;
        using var conn = new SqliteConnection(_connString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE run_history SET ended_utc = $e, outcome = $o, notes = $n WHERE id = $id;";
        cmd.Parameters.AddWithValue("$e", DateTimeOffset.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$o", outcome);
        cmd.Parameters.AddWithValue("$n", (object?)notes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<RunHistoryRow> GetRecent(int limit = 20)
    {
        var rows = new List<RunHistoryRow>();
        using var conn = new SqliteConnection(_connString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, plugin_id, started_utc, ended_utc, outcome, notes FROM run_history ORDER BY id DESC LIMIT $lim;";
        cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 200));
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new RunHistoryRow(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5)));
        }
        return rows;
    }
}
