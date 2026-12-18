using System.Threading.Channels;
using Microsoft.Data.Sqlite;

namespace Apap.Core;

public sealed record HistoryRow(long Id, DateTimeOffset Time, string Plugin, string RouteName, string Status,
    int GoalIndex, int GoalCount, long DurationMs, string RouteId = "", string MapId = "", string Reason = "");
public sealed record Discovery(long Id, DateTimeOffset Time, string Kind, WorldPoint Position,
    string MapId, string Source, string Detail);
public sealed record ResultPage<T>(long Total, IReadOnlyList<T> Items);
public sealed record DiscoveryProof(string Track, string[] Peers, long FirstMs, long LastMs,
    WorldPoint? FirstPoint, WorldPoint? LastPoint, string? Image = null, WorldPoint? Origin = null);
public sealed record TrackPage(IReadOnlyList<WorldPoint> Points, long? Before);
public sealed record Checkpoint(int Next, int Skipped, WorldPoint? LastPosition);

/// <summary>One writer. The control loop hands off only changes in progress and sparse measured samples.</summary>
public sealed partial class RunJournal : IAsyncDisposable
{
    private readonly string _connection;
    private readonly RecentLog _log;
    private readonly Channel<Action<SqliteConnection>> _pending = Channel.CreateBounded<Action<SqliteConnection>>(
        new BoundedChannelOptions(2048) { SingleReader = true, AllowSynchronousContinuations = false });
    private readonly Task _writer;

    public string DirectoryPath { get; }

    public RunJournal(string directory, RecentLog log)
    {
        _log = log;
        DirectoryPath = Directory.CreateDirectory(directory).FullName;
        _connection = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "runs.sqlite3"), DefaultTimeout = 3
        }.ToString();
        using var db = Open();
        Execute(db, """
            PRAGMA journal_mode=WAL;
            PRAGMA journal_size_limit=8388608;
            CREATE TABLE IF NOT EXISTS module_log (attempt INTEGER PRIMARY KEY, flow TEXT, payload TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS module_flow ON module_log(flow, attempt);
            CREATE TABLE IF NOT EXISTS runs (
                id INTEGER PRIMARY KEY, started INTEGER NOT NULL, plugin TEXT NOT NULL,
                label TEXT NOT NULL, status TEXT NOT NULL, goal INTEGER NOT NULL DEFAULT 0,
                total INTEGER NOT NULL, duration INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS progress (
                stamp TEXT PRIMARY KEY, goal INTEGER NOT NULL, skipped INTEGER NOT NULL,
                x REAL, y REAL, updated INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS samples (
                id INTEGER PRIMARY KEY, run INTEGER NOT NULL, x REAL NOT NULL, y REAL NOT NULL);
            CREATE INDEX IF NOT EXISTS sample_run ON samples(run,id);
            CREATE TABLE IF NOT EXISTS discoveries (
                id INTEGER PRIMARY KEY, time INTEGER NOT NULL, kind TEXT NOT NULL,
                x REAL NOT NULL, y REAL NOT NULL, map TEXT NOT NULL, origin TEXT NOT NULL, note TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS discovery_map_kind_time ON discoveries(map,kind,time);
            CREATE TABLE IF NOT EXISTS discovery_quality (id INTEGER PRIMARY KEY REFERENCES discoveries(id) ON DELETE CASCADE,
                rank INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS discovery_proof (
                id INTEGER PRIMARY KEY REFERENCES discoveries(id) ON DELETE CASCADE, track TEXT NOT NULL, proof TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS proof_track ON discovery_proof(track);
            CREATE TABLE IF NOT EXISTS cycles (
                name TEXT NOT NULL, day TEXT NOT NULL, result TEXT NOT NULL, PRIMARY KEY(name,day));
            UPDATE runs SET status='task.interrupted' WHERE status='task.running';
            """);
        // Existing installations keep their runs and samples. New rows carry stable route and map identities.
        foreach (var column in new[] { "route_id", "map_id", "reason" })
        {
            using var check = Query(db, "SELECT count(*) FROM pragma_table_info('runs') WHERE name=$0", column);
            if ((long)check.ExecuteScalar()! == 0)
                Execute(db, $"ALTER TABLE runs ADD COLUMN {column} TEXT NOT NULL DEFAULT ''");
        }
        _writer = Task.Run(WriteLoop);
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(_connection);
        db.Open();
        Execute(db, "PRAGMA foreign_keys = ON;");
        return db;
    }

    private static SqliteCommand Query(SqliteConnection db, string sql, params object?[] args)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        for (int i = 0; i < args.Length; i++) command.Parameters.AddWithValue("$" + i, args[i] ?? DBNull.Value);
        return command;
    }

    private static void Execute(SqliteConnection db, string sql, params object?[] args)
    {
        using var command = Query(db, sql, args);
        command.ExecuteNonQuery();
    }

    private async Task WriteLoop()
    {
        using var db = Open();
        await foreach (var write in _pending.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try { write(db); }
            catch (SqliteException error) { _log.Add("storage.writeFailed", error.SqliteErrorCode.ToString()); }
        }
    }

    private void Enqueue(Action<SqliteConnection> write)
    {
        if (!_pending.Writer.TryWrite(write)) _log.Add("storage.backlog");
    }

    public ModuleLog[] FlowLogs(Guid flow, int page)
    {
        using var db = Open();
        using var command = Query(db, """
            SELECT payload FROM module_log WHERE flow=$0 ORDER BY attempt LIMIT 51 OFFSET $1
            """, flow.ToString(), Math.Max(0L, page) * 50);
        using var reader = command.ExecuteReader();
        var items = new List<ModuleLog>();
        while (reader.Read())
            items.Add(System.Text.Json.JsonSerializer.Deserialize<ModuleLog>(reader.GetString(0), JsonFile.Options)!);
        return items.ToArray();
    }

    public void RecordModule(ModuleLog entry) => Enqueue(db => Execute(db,
        "INSERT OR REPLACE INTO module_log VALUES ($0,$1,$2)", entry.AttemptId, entry.FlowId?.ToString(),
        System.Text.Json.JsonSerializer.Serialize(entry, JsonFile.Options)));

    public void Begin(long id, string plugin, string name, int count, string routeId = "", string mapId = "")
    {
        long stamp = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        Enqueue(db => Execute(db, """
            INSERT INTO runs (id,started,plugin,label,status,total,route_id,map_id) VALUES ($0,$1,$2,$3,'task.running',$4,$5,$6)
            """, id, stamp, plugin, name, count, routeId, mapId));
    }

    public void Finish(long id, string status, int next, long durationMs, string reason = "") => Enqueue(db =>
        Execute(db, "UPDATE runs SET status=$1,goal=$2,duration=$3,reason=$4 WHERE id=$0",
            id, status, next, durationMs, reason));

    public void Sample(long run, WorldPoint point) => Enqueue(db =>
        Execute(db, "INSERT INTO samples(run,x,y) VALUES($0,$1,$2)", run, point.X, point.Y));

    public void SaveProgress(long run, string stamp, Checkpoint value) => Enqueue(db =>
    {
        using var tx = db.BeginTransaction();
        using var cmd = Query(db, """
            INSERT INTO progress VALUES($0,$1,$2,$3,$4,unixepoch())
            ON CONFLICT(stamp) DO UPDATE SET goal=excluded.goal,skipped=excluded.skipped,
                x=excluded.x,y=excluded.y,updated=excluded.updated;
            UPDATE runs SET goal=$1 WHERE id=$5;
            """, stamp, value.Next, value.Skipped, value.LastPosition?.X, value.LastPosition?.Y, run);
        cmd.Transaction = tx;
        cmd.ExecuteNonQuery();
        tx.Commit();
    });

    public Checkpoint? ReadProgress(string stamp)
    {
        using var db = Open();
        using var command = Query(db, "SELECT goal,skipped,x,y FROM progress WHERE stamp=$0", stamp);
        using var row = command.ExecuteReader();
        if (!row.Read()) return null;
        return new(row.GetInt32(0), row.GetInt32(1),
            row.IsDBNull(2) ? null : new WorldPoint(row.GetDouble(2), row.GetDouble(3)));
    }

    public void RecordCycle(string name, DateOnly day, string result, bool replaceExisting) => Enqueue(db =>
        Execute(db, """
            INSERT INTO cycles VALUES($0,$1,$2)
            ON CONFLICT(name,day) DO UPDATE SET result=excluded.result WHERE $3
            """, name, day.ToString("O"), result, replaceExisting));

    public Dictionary<string, string> Cycles(DateOnly day)
    {
        using var db = Open();
        using var command = Query(db, "SELECT name,result FROM cycles WHERE day=$0", day.ToString("O"));
        using var rows = command.ExecuteReader();
        var result = new Dictionary<string, string>();
        while (rows.Read()) result[rows.GetString(0)] = rows.GetString(1);
        return result;
    }

    // Store one row per independently measured track. Upgrading a track must never consume
    // another track's evidence. Legacy and weaker rows remain available for inspection.
    public void RecordDiscovery(string origin, string kind, WorldPoint point, string mapId, string detail, int quality,
        DiscoveryProof? proof = null, DateTimeOffset? observed = null)
    {
        var now = observed ?? DateTimeOffset.Now;
        long start = new DateTimeOffset(now.LocalDateTime.Date).ToUnixTimeMilliseconds();
        long end = new DateTimeOffset(now.LocalDateTime.Date.AddDays(1)).ToUnixTimeMilliseconds();
        string token = proof?.Track ?? Guid.NewGuid().ToString("N");
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y)) return;
        Enqueue(db =>
        {
            using var tx = db.BeginTransaction();
            using var find = Query(db, """
                SELECT d.id,q.rank,d.x,d.y FROM discovery_proof p
                JOIN discoveries d ON p.id=d.id JOIN discovery_quality q ON d.id=q.id
                WHERE p.track=$0 AND d.map=$1 AND d.kind=$2 AND d.origin=$3
                  AND d.time >= $4 AND d.time < $5
                """, token, mapId, kind, origin, start, end);
            find.Transaction = tx;
            long? id = null;
            int prior = -1;
            using (var row = find.ExecuteReader())
                if (row.Read())
                {
                    id = row.GetInt64(0);
                    prior = row.GetInt32(1);
                    // Never relocate an existing marker across the map, even with a reused track ID.
                    if (point.DistanceTo(new(row.GetDouble(2), row.GetDouble(3))) > 10) return;
                }
            if (quality > prior)
            {
                using var change = Query(db, """
                    INSERT INTO discoveries(time,kind,x,y,map,origin,note,id) VALUES ($0,$1,$2,$3,$4,$5,$6,$7)
                    ON CONFLICT(id) DO UPDATE SET time=$0, x=$2, y=$3, note=$6 RETURNING id
                    """, now.ToUnixTimeMilliseconds(), kind, point.X, point.Y, mapId, origin, detail, id);
                change.Transaction = tx;
                id = (long)change.ExecuteScalar()!;
                using var rank = Query(db, "INSERT OR REPLACE INTO discovery_quality(id,rank) VALUES($0,$1)", id, quality);
                rank.Transaction = tx;
                rank.ExecuteNonQuery();
            }
            using var evidence = Query(db, """
                INSERT INTO discovery_proof(id,track,proof) VALUES($0,$1,$2)
                ON CONFLICT(id) DO UPDATE SET proof=excluded.proof
                """, id, token, proof == null ? "" : System.Text.Json.JsonSerializer.Serialize(proof));
            evidence.Transaction = tx;
            evidence.ExecuteNonQuery();
            tx.Commit();
            Interlocked.Increment(ref _revision);
            if (prior < 0) _log.Add(kind, $"{point.X:F1}, {point.Y:F1}");
        });
    }

    public Discovery Mark(string kind, WorldPoint point, string mapId, string source, string detail)
    {
        using var db = Open();
        var now = DateTimeOffset.Now;
        using var cmd = Query(db, """
            INSERT INTO discoveries(time,kind,x,y,map,origin,note) VALUES($0,$1,$2,$3,$4,$5,$6);
            SELECT last_insert_rowid();
            """, now.ToUnixTimeMilliseconds(), kind, point.X, point.Y, mapId, source, detail);
        long id = (long)cmd.ExecuteScalar()!;
        Interlocked.Increment(ref _revision);
        return new(id, now, kind, point, mapId, source, detail);
    }

    public bool DeleteMark(long id)
    {
        using var db = Open();
        using var cmd = Query(db, "DELETE FROM discoveries WHERE id=$0 AND kind='discovery.manual'", id);
        int removed = cmd.ExecuteNonQuery();
        if (removed > 0) Interlocked.Increment(ref _revision);
        return removed > 0;
    }

    private ResultPage<T> Page<T>(string table, int page, int size, Func<SqliteDataReader, T> convert)
    {
        using var db = Open();
        size = Math.Clamp(size, 1, 100);
        using var count = Query(db, $"SELECT COUNT(*) FROM {table}");
        long total = (long)count.ExecuteScalar()!;
        using var cmd = Query(db, $"SELECT * FROM {table} ORDER BY id DESC LIMIT $0 OFFSET $1",
            size, (Math.Max(1, page) - 1L) * size);
        using var reader = cmd.ExecuteReader();
        List<T> items = [];
        while (reader.Read()) items.Add(convert(reader));
        return new(total, items);
    }

    private static DateTimeOffset Local(long stamp) => DateTimeOffset.FromUnixTimeMilliseconds(stamp).ToLocalTime();
    private static HistoryRow HistoryItem(SqliteDataReader r) =>
        new(r.GetInt64(0), Local(r.GetInt64(1)), r.GetString(2), r.GetString(3),
            r.GetString(4), r.GetInt32(5), r.GetInt32(6), r.GetInt64(7), r.GetString(r.GetOrdinal("route_id")),
            r.GetString(r.GetOrdinal("map_id")), r.GetString(r.GetOrdinal("reason")));

    public ResultPage<HistoryRow> History(int page, int size) => Page("runs", page, size, HistoryItem);

    public HistoryRow? LastFinished(string plugin)
    {
        using var db = Open();
        using var cmd = Query(db, """
            SELECT * FROM runs WHERE plugin=$0 AND status<>'task.running'
            ORDER BY started DESC, id DESC LIMIT 1
            """, plugin);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? HistoryItem(reader) : null;
    }

    public TrackPage Track(long id, long? before)
    {
        const int size = 2048;
        using var db = Open();
        using var cmd = Query(db, """
            SELECT id,x,y FROM samples WHERE run=$0 AND id<$1 ORDER BY id DESC LIMIT $2
            """, id, before ?? long.MaxValue, size + 1);
        using var reader = cmd.ExecuteReader();
        List<WorldPoint> points = [];
        long oldest = 0;
        while (points.Count < size && reader.Read())
        {
            oldest = reader.GetInt64(0);
            points.Add(new(reader.GetDouble(1), reader.GetDouble(2)));
        }
        points.Reverse();
        return new(points, points.Count == size && reader.Read() ? oldest : null);
    }

    public async ValueTask DisposeAsync()
    {
        _pending.Writer.TryComplete();
        await _writer.ConfigureAwait(false);
    }
}
