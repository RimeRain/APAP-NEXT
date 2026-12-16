using Apap.Core;
using System.Globalization;

namespace Apap.Games.AzurPromilia;

public sealed record DiscoverySnapshot(IReadOnlyList<Discovery> Rows,
    IReadOnlyDictionary<long, DiscoveryMeasurement> Measurements);

public sealed partial class KiboResources
{
    private readonly Lock _gate = new();
    private long _revision = -1;
    private DiscoverySnapshot? _snapshot;
    private RunJournal? _source;

    public DiscoverySnapshot Snapshot(RunJournal journal)
    {
        lock (_gate)
        {
            long revision = journal.DiscoveryRevision;
            if (_snapshot != null && journal == _source && _revision == revision) return _snapshot;
            _snapshot = Group(journal.ReadDiscoveries());
            _source = journal;
            _revision = revision;
            return _snapshot;
        }
    }

    public static string Origin(long run) => $"patrol:{run}";

    private static long? RunId(Discovery d) =>
        d.Source.StartsWith("patrol:", StringComparison.Ordinal) &&
        long.TryParse(d.Source.AsSpan(7), NumberStyles.None, CultureInfo.InvariantCulture, out long run) && run > 0
            ? run : null;

    public static DiscoveryContext? Lookup(RunJournal journal, DiscoverySnapshot snapshot, long id, string mapId)
    {
        var item = snapshot.Rows.FirstOrDefault(d => d.Id == id && d.MapId == mapId);
        if (item == null) return null;
        return RunId(item) is { } run ? journal.LookupDiscovery(item, run) : new(item, null, "", null);
    }

    // Attach candidates to the strongest location, never to the last attached point. In
    // particular A--B--C cannot make A and C identical by transitive radius expansion.
    private static bool Compatible(DiscoveryMeasurement item, List<DiscoveryMeasurement> group)
    {
        var anchor = group[0];
        double meters = item.Item.Position.DistanceTo(anchor.Item.Position);
        if (meters > 8) return false;
        foreach (var prior in group)
        {
            if (item.Proof is not { } a || prior.Proof is not { } b) continue;
            if (a.Peers?.Contains(b.Track) == true || b.Peers?.Contains(a.Track) == true) return false;
        }
        if (meters <= 4) return true;
        // A moving special can drift beyond the ordinary radius. Require a continuous
        // handoff between two independent near-field observations in the same run.
        if (item.Item.Kind != "discovery.special" || item.Item.Source != anchor.Item.Source ||
            item.Quality < 200 || anchor.Quality < 200 ||
            item.Proof is not { } one || anchor.Proof is not { } two) return false;
        var (before, after) = one.FirstMs < two.FirstMs ? (one, two) : (two, one);
        return after.FirstMs - before.LastMs is >= 0 and <= 3500 &&
            before.LastPoint is { } p && after.FirstPoint is { } q && p.DistanceTo(q) <= 2.5;
    }

    // Input is ordered by measurement quality descending, then by stable record id.
    internal static DiscoverySnapshot Group(IEnumerable<DiscoveryMeasurement> ranked)
    {
        var days = new Dictionary<(DateTime, string, string), List<List<DiscoveryMeasurement>>>();
        var visible = new List<Discovery>();
        var locations = new Dictionary<long, DiscoveryMeasurement>();
        var views = new Dictionary<(DateTime, string, string), WorldPoint>();
        foreach (var obs in ranked)
        {
            var d = obs.Item;
            if (RunId(d) == null ||
                d.Kind is not ("discovery.egg" or "discovery.special"))
            {
                visible.Add(d);
                continue;
            }
            if (obs.Proof is { Image: { Length: > 0 } image, Origin: { } origin })
            {
                var view = (d.Time.Date, d.MapId, image);
                if (views.TryGetValue(view, out var actual) && actual.DistanceTo(origin) > 4) continue;
                views.TryAdd(view, origin);
            }
            var key = (d.Time.Date, d.MapId, d.Kind);
            if (!days.TryGetValue(key, out var groups)) days[key] = groups = [];
            var options = groups.Where(g => Compatible(obs, g)).Take(2).ToArray();
            // A clipped bearing compatible with two measured sites cannot identify either.
            // Retain the raw row without adding a third marker between the sites.
            if (options.Length > 1 && obs.Quality < 200 && options.All(g => g[0].Quality >= 200)) continue;
            if (options.Length == 1) options[0].Add(obs);
            else
            {
                groups.Add([obs]);
                visible.Add(d);
                if (d.Kind == "discovery.special") locations[d.Id] = obs;
            }
        }
        var rows = visible.OrderByDescending(x => x.Time).ThenByDescending(x => x.Id).ToArray();
        return new(Array.AsReadOnly(rows), locations.AsReadOnly());
    }
}
