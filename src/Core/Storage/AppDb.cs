using Microsoft.Data.Sqlite;

namespace APAPNext.Core.Storage;

public sealed record TaskRun(long RunId, string Task, DateTimeOffset Started, string Status, DateTimeOffset? Ended = null);
public sealed record Discovery(string Kind, string MapId, double X, double Y, string Source, string FrameId,
    bool Confirmed = false)
{
    public long Id { get; init; }
    public EggGroup? Group { get; init; }
    public TargetEstimate? Estimate { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Refinement { get; init; }
    public string Review { get; init; } = "active";
    public EvidenceInfo? Evidence { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public Func<(byte[] Photo, byte[] Patch)>? Encode { get; init; }
}
public sealed record EggGroup(string Site, double X, double Y, long[] Members);
public sealed record TargetEstimate(double X, double Y, string? Site, int Bearings, double ErrorMeters);
public sealed record EvidenceInfo(DateTimeOffset Time, string Route, double Confidence, double CenterX, double CenterY,
    double BoxSize, string FirstFrame);
public enum ReviewStatus { Pending, Found, Empty }
public sealed record ChestSnapshot(DateOnly Date, string Region, string PointId, string TpId, string RelativePath,
    double X, double Y, ReviewStatus Status = ReviewStatus.Pending, string Note = "");

// Use on a storage worker, outside capture and UI callbacks. Row IDs survive runId reuse across sessions.
public sealed class AppDb : IDisposable
{
    private readonly SqliteConnection db;

    public AppDb(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        db = new(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, ForeignKeys = true }.ToString());
        try
        {
            db.Open();
            Execute("""
                CREATE TABLE IF NOT EXISTS task_runs (
                    id INTEGER PRIMARY KEY, run_id INTEGER NOT NULL, task TEXT NOT NULL,
                    started TEXT NOT NULL, status TEXT NOT NULL, ended TEXT);
                CREATE TABLE IF NOT EXISTS discoveries (
                    id INTEGER PRIMARY KEY, kind TEXT NOT NULL, map_id TEXT NOT NULL,
                    x REAL NOT NULL, y REAL NOT NULL, source TEXT NOT NULL, frame_id TEXT NOT NULL,
                    confirmed INTEGER NOT NULL CHECK (confirmed IN (0,1)));
                CREATE TABLE IF NOT EXISTS discovery_evidence (
                    id INTEGER PRIMARY KEY REFERENCES discoveries(id) ON DELETE CASCADE,
                    info TEXT NOT NULL, photo BLOB NOT NULL, patch BLOB NOT NULL);
                CREATE INDEX IF NOT EXISTS discovery_frame ON discoveries(frame_id);
                CREATE TABLE IF NOT EXISTS discovery_locations (
                    id INTEGER PRIMARY KEY REFERENCES discoveries(id) ON DELETE CASCADE, estimate TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS discovery_reviews (
                    id INTEGER PRIMARY KEY REFERENCES discoveries(id) ON DELETE CASCADE,
                    status TEXT NOT NULL CHECK(status IN ('active','captured','false_positive')),
                    updated TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS daily_chest_snapshots (
                    id INTEGER PRIMARY KEY, date TEXT NOT NULL, region TEXT NOT NULL,
                    point_id TEXT NOT NULL, tp_id TEXT NOT NULL, relative_path TEXT NOT NULL,
                    x REAL NOT NULL, y REAL NOT NULL, status TEXT NOT NULL CHECK (status IN ('Pending','Found','Empty')),
                    note TEXT NOT NULL);
                CREATE INDEX IF NOT EXISTS chest_review ON daily_chest_snapshots(date,status);
                """);
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    public long AddRun(TaskRun run) => Insert("""
        INSERT INTO task_runs(run_id,task,started,status,ended) VALUES ($0,$1,$2,$3,$4) RETURNING id
        """, run.RunId, run.Task, run.Started, run.Status, run.Ended);

    public TaskRun? GetRun(long id) => Read("SELECT run_id,task,started,status,ended FROM task_runs WHERE id=$0",
        r => new TaskRun(r.GetInt64(0), r.GetString(1), r.GetDateTimeOffset(2), r.GetString(3),
            r.IsDBNull(4) ? null : r.GetDateTimeOffset(4)), id).SingleOrDefault();

    public bool FinishRun(long id, string status, DateTimeOffset ended) =>
        Execute("UPDATE task_runs SET status=$1,ended=$2 WHERE id=$0", id, status, ended);

    public bool DeleteRun(long id) => Execute("DELETE FROM task_runs WHERE id=$0", id);

    public IReadOnlyList<TaskRun> Runs() => Read("""
        SELECT run_id,task,started,status,ended FROM task_runs ORDER BY id DESC
        """, r => new TaskRun(r.GetInt64(0), r.GetString(1), r.GetDateTimeOffset(2), r.GetString(3),
            r.IsDBNull(4) ? null : r.GetDateTimeOffset(4)));

    public long AddDiscovery(Discovery item) => Insert("""
        INSERT INTO discoveries(kind,map_id,x,y,source,frame_id,confirmed) VALUES ($0,$1,$2,$3,$4,$5,$6) RETURNING id
        """, item.Kind, item.MapId, item.X, item.Y, item.Source, item.FrameId, item.Confirmed);

    public Discovery? GetDiscovery(long id) => Read("""
        SELECT kind,map_id,x,y,source,frame_id,confirmed FROM discoveries WHERE id=$0
        """, r => new Discovery(r.GetString(0), r.GetString(1), r.GetDouble(2), r.GetDouble(3),
            r.GetString(4), r.GetString(5), r.GetBoolean(6)), id).SingleOrDefault();

    public bool ConfirmDiscovery(long id, bool confirmed) =>
        Execute("UPDATE discoveries SET confirmed=$1 WHERE id=$0", id, confirmed);

    public bool DeleteDiscovery(long id) => Execute("DELETE FROM discoveries WHERE id=$0", id);

    public Discovery SaveDiscovery(Discovery hit)
    {
        var images = hit.Encode?.Invoke();
        using var transaction = db.BeginTransaction();
        current = transaction;
        try
        {
            long id;
            if (hit.Refinement)
            {
                id = Read("SELECT id FROM discoveries WHERE frame_id=$0 AND map_id=$1 AND kind=$2 AND source='rim_observer' ORDER BY id DESC LIMIT 1",
                    r => r.GetInt64(0), hit.FrameId, hit.MapId, hit.Kind).SingleOrDefault();
                if (id == 0) throw new IOException("缺少对应观测");
            }
            else id = AddDiscovery(hit);
            if (hit.Estimate != null)
                Execute("INSERT OR REPLACE INTO discovery_locations VALUES ($0,$1)", id,
                    System.Text.Json.JsonSerializer.Serialize(hit.Estimate));
            if (images is { } pair && hit.Evidence != null)
                Execute("INSERT INTO discovery_evidence VALUES ($0,$1,$2,$3)", id,
                    System.Text.Json.JsonSerializer.Serialize(hit.Evidence), pair.Photo, pair.Patch);
            transaction.Commit();
            current = null;
            return hit.Refinement ? Discoveries(id).Single() : hit with { Id = id, Encode = null };
        }
        finally { current = null; }
    }

    private SqliteTransaction? current;

    public byte[]? EvidenceImage(long id, bool patch) => Read(patch
        ? "SELECT patch FROM discovery_evidence WHERE id=$0"
        : "SELECT photo FROM discovery_evidence WHERE id=$0", r => (byte[])r[0], id).SingleOrDefault();

    public bool ReviewDiscovery(long id, string status) =>
        status is ("active" or "captured" or "false_positive") && Execute("""
            INSERT INTO discovery_reviews(id,status,updated)
            SELECT id,$1,$2 FROM discoveries WHERE id=$0
            ON CONFLICT(id) DO UPDATE SET status=excluded.status,updated=excluded.updated
            """, id, status, DateTimeOffset.UtcNow);

    public IReadOnlyList<Discovery> Discoveries(long? only = null) => Read("""
        SELECT kind,map_id,x,y,source,frame_id,confirmed,d.id,coalesce(r.status,'active'),e.info,l.estimate
        FROM discoveries d LEFT JOIN discovery_reviews r ON d.id=r.id
        LEFT JOIN discovery_evidence e ON e.id=d.id LEFT JOIN discovery_locations l ON l.id=d.id WHERE ($0 IS NULL OR d.id=$0) ORDER BY d.id DESC
        """, r => new Discovery(r.GetString(0), r.GetString(1), r.GetDouble(2), r.GetDouble(3),
            r.GetString(4), r.GetString(5), r.GetBoolean(6))
            {
                Id = r.GetInt64(7), Review = r.GetString(8),
                Estimate = r.IsDBNull(10) ? null : System.Text.Json.JsonSerializer.Deserialize<TargetEstimate>(r.GetString(10)),
                Evidence = r.IsDBNull(9) ? null : System.Text.Json.JsonSerializer.Deserialize<EvidenceInfo>(r.GetString(9))
            }, only);

    public long AddSnapshot(ChestSnapshot item)
    {
        if (item.RelativePath.Split('/', '\\').Any(p => string.IsNullOrWhiteSpace(p) || p is "." or ".." || p.Contains(':')))
            throw new ArgumentException("Expected a relative capture path", nameof(item));
        return Insert("""
            INSERT INTO daily_chest_snapshots(date,region,point_id,tp_id,relative_path,x,y,status,note)
            VALUES ($0,$1,$2,$3,$4,$5,$6,$7,$8) RETURNING id
            """, item.Date, item.Region, item.PointId, item.TpId, item.RelativePath, item.X, item.Y,
            item.Status.ToString(), item.Note);
    }

    public (DateOnly Date, string PointId, string RelativePath) SnapshotImage(long id) => Read("""
        SELECT date,point_id,relative_path FROM daily_chest_snapshots WHERE id=$0
        """, r => (r.GetFieldValue<DateOnly>(0), r.GetString(1), r.GetString(2)), id).Single();

    public IReadOnlyList<(long Id, ChestSnapshot Item)> Snapshots(DateOnly? date, string? region = null,
        ReviewStatus? status = null) => Read("""
        SELECT id,region,point_id,tp_id,relative_path,x,y,status,note,date FROM daily_chest_snapshots
        WHERE ($0 IS NULL OR date=$0) AND ($1 IS NULL OR region=$1) AND ($2 IS NULL OR status=$2)
        ORDER BY date DESC,id
        """, r => (r.GetInt64(0), new ChestSnapshot(r.GetFieldValue<DateOnly>(9), r.GetString(1), r.GetString(2), r.GetString(3),
            r.GetString(4), r.GetDouble(5), r.GetDouble(6), Enum.Parse<ReviewStatus>(r.GetString(7)), r.GetString(8))),
        date, region, status?.ToString());

    public bool Review(long id, ReviewStatus status, string note) =>
        Execute("UPDATE daily_chest_snapshots SET status=$1,note=$2 WHERE id=$0", id, status.ToString(), note);

    public bool DeleteSnapshot(long id) => Execute("DELETE FROM daily_chest_snapshots WHERE id=$0", id);

    private SqliteCommand Command(string sql, object?[] values)
    {
        var command = db.CreateCommand();
        command.Transaction = current;
        command.CommandText = sql;
        for (var i = 0; i < values.Length; i++) command.Parameters.AddWithValue($"${i}", values[i] ?? DBNull.Value);
        return command;
    }

    private long Insert(string sql, params object?[] values)
    {
        using var command = Command(sql, values);
        return (long)command.ExecuteScalar()!;
    }

    private bool Execute(string sql, params object?[] values)
    {
        using var command = Command(sql, values);
        return command.ExecuteNonQuery() > 0;
    }

    private List<T> Read<T>(string sql, Func<SqliteDataReader, T> parse, params object?[] values)
    {
        using var command = Command(sql, values);
        using var reader = command.ExecuteReader();
        var results = new List<T>();
        while (reader.Read()) results.Add(parse(reader));
        return results;
    }

    public void Dispose() => db.Dispose();
}
