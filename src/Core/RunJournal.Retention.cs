using System.Text.Json;

namespace Apap.Core;

public sealed partial class RunJournal
{
    private long _retentionRevision;
    public long RetentionRevision => Volatile.Read(ref _retentionRevision);

    public sealed record HistorySize(long Batches, long Runs, long Samples, long Discoveries, long Reviewed,
        [property: System.Text.Json.Serialization.JsonIgnore] long Changes,
        [property: System.Text.Json.Serialization.JsonIgnore] long Revision);

    public void ExpireHistory(string plugin, IReadOnlyList<string> kinds, int days, DateTimeOffset now)
    {
        if (days <= 0) return;
        Enqueue(db => History(db, plugin, kinds, now.AddDays(-days), true, null));
    }

    // Preview and confirmation share the journal writer. Reject intervening writes,
    // including review changes made on another connection.
    public Task<HistorySize> HistoryAsync(string plugin, IReadOnlyList<string> kinds, DateTimeOffset cutoff,
        HistorySize? expected = null)
    {
        var result = new TaskCompletionSource<HistorySize>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.Writer.TryWrite(db =>
        {
            try { result.SetResult(History(db, plugin, kinds, cutoff, expected != null, expected)); }
            catch (Exception error) { result.SetException(error); }
        })) result.SetException(new DataError("storage.backlog"));
        return result.Task;
    }

    private HistorySize History(Microsoft.Data.Sqlite.SqliteConnection db, string plugin, IReadOnlyList<string> kinds,
        DateTimeOffset cutoff, bool apply, HistorySize? expected)
    {
        using var tx = db.BeginTransaction();
        long Count(string sql)
        {
            using var query = Query(db, sql);
            query.Transaction = tx;
            return (long)query.ExecuteScalar()!;
        }
        long changes = Count("SELECT total_changes()");
        long revision = Count("PRAGMA data_version");
        using var select = Query(db, """
                CREATE TEMP TABLE expired_batches(id INTEGER PRIMARY KEY);
                INSERT INTO expired_batches
                SELECT b.id FROM batches b
                WHERE b.plugin=$0 AND b.closed<>0 AND b.started<$1
                  AND NOT EXISTS (
                    SELECT 1 FROM runs r WHERE r.plugin=b.plugin AND r.batch=b.id
                      AND (r.status='task.running' OR r.started+max(r.duration,0)>=$1));

                CREATE TEMP TABLE expired_runs(id INTEGER PRIMARY KEY);
                INSERT INTO expired_runs
                SELECT r.id FROM runs r
                WHERE r.plugin=$0 AND r.status<>'task.running' AND r.started+max(r.duration,0)<$1
                  AND (r.batch=0 OR r.batch IN expired_batches OR NOT EXISTS (
                    SELECT 1 FROM batches b WHERE b.id=r.batch AND b.plugin=r.plugin));

                -- Legacy observations may have no surviving run. Require an exact numeric
                -- origin and protect other plugins that shared the scanner's origin prefix.
                CREATE TEMP TABLE expired_discoveries(id INTEGER PRIMARY KEY);
                INSERT INTO expired_discoveries SELECT id FROM discoveries
                WHERE time<$1 AND kind IN (SELECT value FROM json_each($2))
                  AND origin=$0||':'||CAST(substr(origin,length($0)+2) AS INTEGER)
                  AND NOT EXISTS (
                    SELECT 1 FROM runs r WHERE r.id=CAST(substr(origin,length($0)+2) AS INTEGER)
                      AND (r.plugin<>$0 OR r.status='task.running'));

                """, plugin, cutoff.ToUnixTimeMilliseconds(), JsonSerializer.Serialize(kinds));
        select.Transaction = tx;
        select.ExecuteNonQuery();
        var size = new HistorySize(Count("SELECT count(*) FROM expired_batches"), Count("SELECT count(*) FROM expired_runs"),
            Count("SELECT count(*) FROM samples WHERE run IN expired_runs"), Count("SELECT count(*) FROM expired_discoveries"),
            Count("SELECT count(*) FROM discovery_review WHERE id IN expired_discoveries AND state<>''"),
            apply ? changes : Count("SELECT total_changes()"), revision);
        if (expected != null && expected != size) throw new DataError("storage.stale");
        if (!apply || size.Batches + size.Runs + size.Discoveries == 0) return size;
        using var remove = Query(db, """
                DELETE FROM discoveries WHERE id IN expired_discoveries;
                DELETE FROM samples WHERE run IN expired_runs;
                DELETE FROM completions WHERE run IN expired_runs;
                DELETE FROM module_log WHERE attempt IN expired_runs;
                DELETE FROM runs WHERE id IN expired_runs;
                DELETE FROM batch_plans WHERE (batch,slot) IN (
                    SELECT b.id, json_extract(job.value,'$.Index')
                    FROM batches b, json_each(b.selection) job
                    WHERE b.plugin=$0 AND b.id IN expired_batches);
                DELETE FROM batches WHERE plugin=$0 AND id IN expired_batches;
                DROP TABLE expired_discoveries;
                DROP TABLE expired_runs;
                DROP TABLE expired_batches;
                """, plugin);
        remove.Transaction = tx;
        remove.ExecuteNonQuery();
        tx.Commit();
        Interlocked.Increment(ref _revision);
        Interlocked.Increment(ref _retentionRevision);
        _log.Add("storage.historyExpired", $"{cutoff.LocalDateTime:yyyy-MM-dd HH:mm:ss}");
        return size;
    }
}
