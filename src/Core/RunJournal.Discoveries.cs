namespace Apap.Core;

public sealed record DiscoveryMeasurement(Discovery Item, int Quality, DiscoveryProof? Proof);
public sealed record DiscoveryContext(Discovery Item, long? RunId, string RouteName, string? Track);

public sealed partial class RunJournal
{
    private long _revision;
    public long DiscoveryRevision => Volatile.Read(ref _revision);

    public IEnumerable<DiscoveryMeasurement> ReadDiscoveries()
    {
        using var db = Open();
        using var cmd = Query(db, """
            SELECT d.id,d.time,d.kind,d.x,d.y,d.map,d.origin,d.note,COALESCE(q.rank,0),p.proof FROM discoveries d
            LEFT JOIN discovery_quality q ON q.id=d.id LEFT JOIN discovery_proof p ON p.id=d.id
            ORDER BY COALESCE(q.rank,0) DESC,d.id
            """);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var d = new Discovery(r.GetInt64(0), Local(r.GetInt64(1)), r.GetString(2),
                new(r.GetDouble(3), r.GetDouble(4)), r.GetString(5), r.GetString(6), r.GetString(7));
            DiscoveryProof? proof = null;
            if (!r.IsDBNull(9) && r.GetString(9) is { Length: > 0 } json)
            {
                try { proof = System.Text.Json.JsonSerializer.Deserialize<DiscoveryProof>(json); }
                catch (System.Text.Json.JsonException) { /* A damaged proof cannot extend the radius. */ }
            }
            yield return new(d, r.GetInt32(8), proof);
        }
    }

    public DiscoveryContext? LookupDiscovery(Discovery item, long run)
    {
        using var db = Open();
        using var query = Query(db, """
            SELECT p.track, r.label FROM discoveries d
            LEFT JOIN discovery_proof p ON p.id=d.id
            LEFT JOIN runs r ON r.id=$2 AND (r.map_id=d.map OR r.map_id='')
            WHERE d.id=$0 AND d.map=$1 AND d.origin=$3
            """, item.Id, item.MapId, run, item.Source);
        using var row = query.ExecuteReader();
        if (!row.Read()) return null;
        return new(item, run, row.IsDBNull(1) ? "" : row.GetString(1), row.IsDBNull(0) ? null : row.GetString(0));
    }
}
