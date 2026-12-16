using System.Globalization;

namespace Apap.Core;

public sealed record DiscoveryMeasurement(Discovery Item, int Quality, DiscoveryProof? Proof);

/// <summary>The visible rows and their location evidence come from the same database read.</summary>
public sealed record DiscoverySnapshot(IReadOnlyList<Discovery> Rows,
    IReadOnlyDictionary<long, DiscoveryMeasurement> Measurements);

public sealed record DiscoveryContext(Discovery Item, long? RunId, string RouteName, string? Track);

public sealed partial class RunJournal
{
    private DiscoverySnapshot? _locations;

    public DiscoverySnapshot DiscoverySnapshot()
    {
        lock (_displayLock)
        {
            DisplayRows();
            return _locations!;
        }
    }

    private static bool IsAutoSpecial(Discovery d) =>
        d.Kind == "discovery.special" && d.Source.StartsWith("patrol:", StringComparison.Ordinal) &&
        long.TryParse(d.Source.AsSpan(7), NumberStyles.None, CultureInfo.InvariantCulture, out long id) && id > 0;

    /// <summary>The display identity is the representative after de-duplication. A nearby
    /// location, similar time or matching route name cannot establish image ownership.</summary>
    public DiscoveryContext? LookupDiscovery(long id, string mapId)
    {
        var item = DisplayRows().FirstOrDefault(x => x.Id == id && x.MapId == mapId);
        if (item == null) return null;
        if (!item.Source.StartsWith("patrol:", StringComparison.Ordinal) ||
            !long.TryParse(item.Source.AsSpan(7), NumberStyles.None, CultureInfo.InvariantCulture, out long run))
            return new(item, null, "", null);

        using var db = Open();
        using var query = Query(db, """
            SELECT p.track, r.label FROM discoveries d
            LEFT JOIN discovery_proof p ON p.id=d.id
            LEFT JOIN runs r ON r.id=$2 AND (r.map_id=d.map OR r.map_id='')
            WHERE d.id=$0 AND d.map=$1 AND d.origin=$3
            """, id, mapId, run, item.Source);
        using var row = query.ExecuteReader();
        if (!row.Read()) return null;
        return new(item, run, row.IsDBNull(1) ? "" : row.GetString(1), row.IsDBNull(0) ? null : row.GetString(0));
    }
}
