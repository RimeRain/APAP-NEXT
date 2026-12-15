using System.Threading.Channels;
using Microsoft.Data.Sqlite;

namespace Apap.Core;

public sealed record HistoryRow(long Id, DateTimeOffset Time, string Plugin, string RouteName, string Status,
    int GoalIndex, int GoalCount, long DurationMs);
public sealed record Discovery(long Id, DateTimeOffset Time, string Kind, WorldPoint Position,
    string MapId, string Source, string Detail);
public sealed record ResultPage<T>(long Total, IReadOnlyList<T> Items);
public sealed record TrackPage(IReadOnlyList<WorldPoint> Points, long? Before);
public sealed record Checkpoint(int Next, int Skipped, WorldPoint? LastPosition);

/// <summary>One writer. The control loop hands off only changes in progress and sparse measured samples.</summary>
public sealed class RunJournal : IAsyncDisposable
{
    private readonly string _connection;
    private readonly RecentLog _log;
    private readonly Channel<Action<SqliteConnection>> _pending = Channel.CreateBounded<Action<SqliteConnection>>(
        new BoundedChannelOptions(2048) { SingleReader = true, AllowSynchronousContinuations = false });
    private readonly Task _writer;

    public RunJournal(string directory, RecentLog log)
    {
        _log = log;
        Directory.CreateDirectory(directory);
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
            CREATE TABLE IF NOT EXISTS cycles (
                name TEXT NOT NULL, day TEXT NOT NULL, result TEXT NOT NULL, PRIMARY KEY(name,day));
            UPDATE runs SET status='task.interrupted' WHERE status='task.running';
            """);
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

    public void Begin(long id, string plugin, string name, int count)
    {
        long stamp = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        Enqueue(db => Execute(db, """
            INSERT INTO runs (id,started,plugin,label,status,total) VALUES ($0,$1,$2,$3,'task.running',$4)
            """, id, stamp, plugin, name, count));
    }

    public void Finish(long id, string status, int next, long durationMs) => Enqueue(db =>
        Execute(db, "UPDATE runs SET status=$1,goal=$2,duration=$3 WHERE id=$0", id, status, next, durationMs));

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

    public Discovery Mark(string kind, WorldPoint point, string mapId, string source, string detail)
    {
        using var db = Open();
        var now = DateTimeOffset.Now;
        using var cmd = Query(db, """
            INSERT INTO discoveries(time,kind,x,y,map,origin,note) VALUES($0,$1,$2,$3,$4,$5,$6);
            SELECT last_insert_rowid();
            """, now.ToUnixTimeMilliseconds(), kind, point.X, point.Y, mapId, source, detail);
        return new((long)cmd.ExecuteScalar()!, now, kind, point, mapId, source, detail);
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
    public ResultPage<HistoryRow> History(int page, int size) => Page("runs", page, size, r =>
        new HistoryRow(r.GetInt64(0), Local(r.GetInt64(1)), r.GetString(2), r.GetString(3),
            r.GetString(4), r.GetInt32(5), r.GetInt32(6), r.GetInt64(7)));

    public ResultPage<Discovery> Discoveries(int page, int size) => Page("discoveries", page, size, r =>
        new Discovery(r.GetInt64(0), Local(r.GetInt64(1)), r.GetString(2), new(r.GetDouble(3), r.GetDouble(4)),
            r.GetString(5), r.GetString(6), r.GetString(7)));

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
