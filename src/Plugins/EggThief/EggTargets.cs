using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.EggThief;

public sealed record Nest(string Id, string Name, WorldPoint At, double Z, bool Suspect = false);

public sealed record EggResult(DateTimeOffset Time, string Map, string Id, string Name, string Reason,
    WorldPoint? Measured, double? Error, int Attempts, string? Evidence = null, string? EggName = null,
    long? AttemptId = null, int? Interactions = null)
{
    public bool SameReceipt(EggResult other) => AttemptId == other.AttemptId &&
        Map == other.Map && Id == other.Id && Time == other.Time;

    public static bool ValidEvidence(string? name) => name is { Length: 36 } && name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
        && Guid.TryParseExact(name[..32], "N", out _);

    // Evidence may be shared by several receipts; every owner must be eligible.
    public static IEnumerable<string> ExpiredEvidence(IEnumerable<EggResult> rows, DateTimeOffset cutoff, DateTime day) =>
        rows.Where(r => ValidEvidence(r.Evidence)).GroupBy(r => r.Evidence!, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.All(r => r.Time < cutoff && DiscoverySnapshot.ScanDay(r.Time) < day))
            .Select(group => group.Key);
}

public static class EggTargets
{
    // A confirmed pickup wins even if a later attempt at the same nest failed.
    private static IEnumerable<EggResult> DailyResults(IEnumerable<EggResult> rows, DateTime day) =>
        rows.Where(r => DiscoverySnapshot.ScanDay(r.Time) == day)
            .GroupBy(r => (r.Map, r.Id))
            .Select(g => g.OrderByDescending(r => r.Reason == "egg.taken").ThenByDescending(r => r.Time).First());

    // The caller supplies a single map and intersects Failed with the current candidates.
    public static (HashSet<string> Taken, HashSet<string> Failed) Daily(IEnumerable<EggResult> rows, DateTime day)
    {
        HashSet<string> taken = [], failed = [];
        foreach (var row in DailyResults(rows, day))
            (row.Reason == "egg.taken" ? taken : failed).Add(row.Id);
        return (taken, failed);
    }

    public static EggResult[] Retain(IEnumerable<EggResult> rows, DateTime day)
    {
        const int limit = 1000;
        var newest = rows.OrderByDescending(r => r.Time).ToArray();
        if (newest.Length <= limit) return newest;

        var required = DailyResults(newest, day).OrderByDescending(r => r.Reason == "egg.taken").Take(limit).ToHashSet();
        List<EggResult> kept = new(limit);
        foreach (var row in newest)
        {
            if (required.Remove(row) || kept.Count + required.Count < limit) kept.Add(row);
            if (kept.Count == limit) break;
        }
        return [.. kept];
    }

    public static Nest[] Sites(KiboMap map) => [.. map.Sites.Where(s => s.Kind == "egg" && s.Altitude != null)
        .Select(s => new Nest(s.Id, s.Label, new(s.X, s.Y), s.Altitude!.Value))];

    public static Nest? Match(Nest[] sites, AtlasInfo atlas, WorldPoint position)
    {
        var nearest = sites.Select(n => (Site: n, D: atlas.DistanceMeters(n.At, position)))
            .OrderBy(p => p.D).Take(2).ToArray();
        if (nearest.Length == 0 || nearest[0].D > 10 ||
            nearest.Length > 1 && nearest[1].D - nearest[0].D < Math.Min(5, .8 + nearest[0].D)) return null;
        return nearest[0].Site;
    }

    public static Nest[] Today(KiboMap map, AtlasInfo atlas, DiscoverySnapshot discoveries, DateTime day)
    {
        var sites = Sites(map);
        Dictionary<string, Nest> result = [];
        foreach (var row in discoveries.Rows)
        {
            if (row.MapId != map.MapId || row.Kind is not ("discovery.egg" or "discovery.suspectEgg") ||
                !string.IsNullOrEmpty(row.Review) || DiscoverySnapshot.ScanDay(row.Time) != day ||
                discoveries.Unlocated(row)) continue;
            if (Match(sites, atlas, row.Position) is not { } site) continue;
            if (!result.TryGetValue(site.Id, out var prior) || prior.Suspect)
                result[site.Id] = site with { Suspect = row.Kind == "discovery.suspectEgg" };
        }
        return [.. result.Values];
    }
}
