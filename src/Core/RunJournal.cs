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
    public void RecordDiscovery(long run, string kind, WorldPoint point, string mapId, string detail, int quality,
        DiscoveryProof? proof = null, DateTimeOffset? observed = null)
    {
        var now = observed ?? DateTimeOffset.Now;
        long start = new DateTimeOffset(now.LocalDateTime.Date).ToUnixTimeMilliseconds();
        long end = new DateTimeOffset(now.LocalDateTime.Date.AddDays(1)).ToUnixTimeMilliseconds();
        string token = proof?.Track ?? Guid.NewGuid().ToString("N");
        string origin = $"patrol:{run}";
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

    public HistoryRow? LastPatrol()
    {
        using var db = Open();
        using var cmd = Query(db, """
            SELECT * FROM runs WHERE plugin='patrol' AND status<>'task.running'
            ORDER BY started DESC, id DESC LIMIT 1
            """);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? HistoryItem(reader) : null;
    }

    private long _revision;
    private (long Revision, Discovery[]? Rows) _shown;
    private readonly Lock _displayLock = new();
    private sealed record Observation(Discovery Item, int Rank, DiscoveryProof? Evidence);

    // Attach candidates to the strongest location, never to the last attached point. In
    // particular A--B--C cannot make A and C identical by transitive radius expansion.
    private static bool Compatible(Observation item, List<Observation> group)
    {
        var anchor = group[0];
        double meters = item.Item.Position.DistanceTo(anchor.Item.Position);
        if (meters > 8) return false;
        foreach (var prior in group)
        {
            if (item.Evidence is not { } a || prior.Evidence is not { } b) continue;
            if (a.Peers?.Contains(b.Track) == true || b.Peers?.Contains(a.Track) == true) return false;
        }
        if (meters <= 4) return true;
        // A moving special can drift beyond the ordinary radius. Require a continuous
        // handoff between two independent near-field observations in the same run.
        if (item.Item.Kind != "discovery.special" || item.Item.Source != anchor.Item.Source ||
            item.Rank < 200 || anchor.Rank < 200 ||
            item.Evidence is not { } one || anchor.Evidence is not { } two) return false;
        var (before, after) = one.FirstMs < two.FirstMs ? (one, two) : (two, one);
        return after.FirstMs - before.LastMs is >= 0 and <= 3500 &&
            before.LastPoint is { } p && after.FirstPoint is { } q && p.DistanceTo(q) <= 2.5;
    }

    private Discovery[] DisplayRows()
    {
        lock (_displayLock)
        {
            long revision = Volatile.Read(ref _revision);
            if (_shown.Rows != null && _shown.Revision == revision) return _shown.Rows;
            using var db = Open();
            using var cmd = Query(db, """
                SELECT d.id,d.time,d.kind,d.x,d.y,d.map,d.origin,d.note,COALESCE(q.rank,0),p.proof FROM discoveries d
                LEFT JOIN discovery_quality q ON q.id=d.id LEFT JOIN discovery_proof p ON p.id=d.id
                ORDER BY COALESCE(q.rank,0) DESC,d.id
                """);
            using var r = cmd.ExecuteReader();
            var days = new Dictionary<(DateTime, string, string), List<List<Observation>>>();
            var visible = new List<Discovery>();
            var locations = new Dictionary<long, DiscoveryMeasurement>();
            var views = new Dictionary<(DateTime, string, string), WorldPoint>();
            while (r.Read())
            {
                var d = new Discovery(r.GetInt64(0), Local(r.GetInt64(1)), r.GetString(2),
                    new(r.GetDouble(3), r.GetDouble(4)), r.GetString(5), r.GetString(6), r.GetString(7));
                if (!d.Source.StartsWith("patrol:", StringComparison.Ordinal) ||
                    d.Kind is not ("discovery.egg" or "discovery.special"))
                {
                    visible.Add(d);
                    continue;
                }
                DiscoveryProof? proof = null;
                if (!r.IsDBNull(9) && r.GetString(9) is { Length: > 0 } json)
                {
                    try { proof = System.Text.Json.JsonSerializer.Deserialize<DiscoveryProof>(json); }
                    catch (System.Text.Json.JsonException) { /* A damaged proof cannot extend the radius. */ }
                }
                if (proof is { Image: { Length: > 0 } image, Origin: { } origin })
                {
                    var view = (d.Time.Date, d.MapId, image);
                    if (views.TryGetValue(view, out var actual) && actual.DistanceTo(origin) > 4) continue;
                    views.TryAdd(view, origin);
                }
                var obs = new Observation(d, r.GetInt32(8), proof);
                var key = (d.Time.Date, d.MapId, d.Kind);
                if (!days.TryGetValue(key, out var groups)) days[key] = groups = [];
                var options = groups.Where(g => Compatible(obs, g)).Take(2).ToArray();
                // A clipped bearing compatible with two measured sites cannot identify either.
                // Retain the raw row without adding a third marker between the sites.
                if (options.Length > 1 && obs.Rank < 200 && options.All(g => g[0].Rank >= 200)) continue;
                if (options.Length == 1) options[0].Add(obs);
                else
                {
                    groups.Add([obs]);
                    visible.Add(d);
                    if (IsAutoSpecial(d)) locations[d.Id] = new(d, obs.Rank, proof);
                }
            }
            var rows = visible.OrderByDescending(x => x.Time).ThenByDescending(x => x.Id).ToArray();
            _locations = new(Array.AsReadOnly(rows), locations.AsReadOnly());
            _shown = (revision, rows);
            return rows;
        }
    }

    public ResultPage<Discovery> Discoveries(int page, int size)
    {
        var rows = DisplayRows();
        size = Math.Clamp(size, 1, 100);
        long offset = (Math.Max(1, page) - 1L) * size;
        return new(rows.Length, offset >= rows.Length ? [] : rows.Skip((int)offset).Take(size).ToArray());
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
