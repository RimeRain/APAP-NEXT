using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.EggThief;

public sealed record Nest(string Id, string Name, WorldPoint At, double Z, bool Suspect = false);

public static class EggTargets
{
    public static Nest[] Sites(KiboMap map) => [.. map.Sites.Where(s => s.Kind == "egg" && s.Altitude != null)
        .Select(s => new Nest(s.Id, s.Label, new(s.X, s.Y), s.Altitude!.Value))];

    public static Nest[] Today(KiboMap map, AtlasInfo atlas, DiscoverySnapshot discoveries, DateTime day)
    {
        var sites = Sites(map);
        Dictionary<string, Nest> result = [];
        foreach (var row in discoveries.Rows)
        {
            if (row.MapId != map.MapId || row.Kind is not ("discovery.egg" or "discovery.suspectEgg") ||
                !string.IsNullOrEmpty(row.Review) || DiscoverySnapshot.ScanDay(row.Time) != day ||
                discoveries.Unlocated(row)) continue;
            var nearest = sites.Select(n => (Site: n, D: atlas.DistanceMeters(n.At, row.Position)))
                .OrderBy(p => p.D).Take(2).ToArray();
            if (nearest.Length == 0 || nearest[0].D > 10 ||
                nearest.Length > 1 && nearest[1].D - nearest[0].D < Math.Min(5, .8 + nearest[0].D)) continue;
            var site = nearest[0].Site;
            if (!result.TryGetValue(site.Id, out var prior) || prior.Suspect)
                result[site.Id] = site with { Suspect = row.Kind == "discovery.suspectEgg" };
        }
        return [.. result.Values];
    }
}
