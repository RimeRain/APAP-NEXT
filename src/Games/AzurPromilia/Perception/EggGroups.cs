using APAPNext.Core.Storage;

namespace APAPNext.Games.AzurPromilia.Perception;

// Only affects presentation. Never replace an observation, screenshot or human review.
public static class EggGroups
{
    public static Discovery[] Attach(IEnumerable<Discovery> source, IReadOnlyList<EggSite> sites, double units)
    {
        var rows = source.Select(d => d with { Group = null }).ToArray();
        if (units <= 0) return rows;
        var groups = new Dictionary<long, EggGroup>();
        foreach (var run in rows.Where(d => (d.Kind is "egg" or "special_kibo") && d.Confirmed && d.Evidence != null)
            .GroupBy(d => (d.MapId, d.Kind, d.Evidence!.Route, Run: d.FrameId.Split(':')[0])))
        {
            if (!long.TryParse(run.Key.Run, out _) || run.Any(r => !r.FrameId.Contains(':'))) continue;
            var pending = run.OrderBy(d => d.Evidence!.Time).ToArray();
            // Seed shared identities only from confirmed bindings, or mutually close, precise fixes.
            var known = pending.Where(r => r.Estimate?.Site != null)
                .Select(r => new EggSite(r.Estimate!.Site!, r.Estimate.X, r.Estimate.Y)).DistinctBy(s => s.Id).ToArray();
            var catalog = run.Key.Kind == "egg" ? sites.Concat(known).DistinctBy(s => s.Id).ToArray() : known;
            var precise = pending.Where(p => p.Estimate is { Site: null, ErrorMeters: <= 8, Bearings: >= 2 }).ToArray();
            var assigned = new Dictionary<Discovery, EggSite>();
            foreach (var row in pending)
            {
                if (run.Key.Kind == "special_kibo" && row.Estimate == null) continue;
                var options = catalog.Where(s => Fits(row, s, units)).Take(2).ToArray();
                if (options.Length == 1) assigned[row] = options[0];
                else if (options.Length == 0 && row.Estimate is { Site: null, ErrorMeters: <= 8, Bearings: >= 2 })
                {
                    bool Close(Discovery a, Discovery b) => double.Hypot(a.Estimate!.X - b.Estimate!.X,
                        a.Estimate.Y - b.Estimate.Y) <= 5 * units;
                    var cluster = precise.Where(p => Seconds(p, row) <= 30 && Close(p, row)).Take(17).ToArray();
                    if (cluster.Length is >= 2 and <= 16 && cluster.All(p => cluster.All(q => Close(p, q))))
                        assigned[row] = new($"geometry-{cluster.Min(p => p.Id)}",
                            cluster.Average(p => p.Estimate!.X), cluster.Average(p => p.Estimate!.Y));
                }
            }
            // Use only independent anchors, never chain one ambiguous assignment to another.
            // A close minimap projection can distinguish two nests on almost the same ray.
            if (run.Key.Kind == "egg")
            {
                var seeds = assigned.Where(p => p.Key.Estimate?.Site != null ||
                    p.Key.Source == "minimap_estimate").ToArray();
                foreach (var rim in pending.Where(r => r.Source == "rim_observer" && r.Estimate == null &&
                    !assigned.ContainsKey(r)))
                {
                    var plausible = catalog.Where(s => Fits(rim, s, units)).ToArray();
                    if (plausible.Length < 2) continue;
                    var matches = seeds.Where(p => plausible.Contains(p.Value) && Seconds(p.Key, rim) <= 12 &&
                        double.Hypot(p.Key.X - rim.X, p.Key.Y - rim.Y) <= 120 * units)
                        .Select(p => p.Value).Distinct().ToArray();
                    if (matches.Length != 1) continue;
                    var site = matches[0];
                    if (pending.Any(r => r.Id != rim.Id && r.Source == rim.Source &&
                        Seconds(r, rim) < .6 && Fits(r, site, units))) continue;
                    assigned[rim] = site;
                }
            }
            // Preserve co-visible neighbors. A position-only cluster is local to one short visit.
            var local = pending.Where(r => r.Source == "minimap_estimate" && r.Estimate == null && !assigned.ContainsKey(r)).ToArray();
            foreach (var row in local)
            {
                var close = local.Where(r => Seconds(row, r) <= 30 && double.Hypot(row.X - r.X, row.Y - r.Y) < 12)
                    .Take(17).ToArray();
                if (close.Length is < 2 or > 16 || close.Any(a => close.Any(b =>
                    double.Hypot(a.X - b.X, a.Y - b.Y) >= 12))) continue;
                assigned[row] = new($"local-{close.Min(p => p.Id)}", close.Average(p => p.X), close.Average(p => p.Y));
            }
            foreach (var row in pending.Where(r => r.Source == "world_observer"))
            {
                // A lone buoy has no range. Require either a simultaneous rim sighting or
                // a very close nest corroborated by a later/earlier minimap sighting.
                if (pending.Any(r => r.Id != row.Id && r.Source == row.Source && Seconds(r, row) < .6)) continue;
                var options = assigned.Where(p => p.Key.Source != "world_observer" &&
                    (Seconds(p.Key, row) <= 1 && double.Hypot(p.Key.X - row.X, p.Key.Y - row.Y) <= 15 * units ||
                     row.Kind == "egg" && Seconds(p.Key, row) <= 25 && double.Hypot(p.Value.X - row.X, p.Value.Y - row.Y) <= 15 * units))
                    .Select(p => p.Value).Distinct().Take(2).ToArray();
                if (options.Length == 1) assigned[row] = options[0];
            }
            foreach (var cluster in assigned.GroupBy(p => p.Value))
            {
                var members = cluster.Select(p => p.Key).OrderBy(d => d.Evidence!.Time).ToArray();
                bool fixedSite = known.Contains(cluster.Key) && members.All(r => r.Estimate?.Site == cluster.Key.Id || r.Source == "world_observer");
                for (int first = 0; first < members.Length;)
                {
                    int end = first + 1;
                    while (end < members.Length && (fixedSite || Seconds(members[first], members[end]) <= 30)) end++;
                    var batch = members[first..end];
                    first = end;
                    if (batch.Length < 2 || batch.All(d => d.Source == "world_observer") ||
                        batch.GroupBy(d => (d.Source, d.Evidence!.Time)).Any(g => g.Count() > 1) ||
                        batch.GroupBy(d => (d.Source, Frame: d.FrameId.Split(':')[1])).Any(g => g.Count() > 1)) continue;
                    var group = new EggGroup(cluster.Key.Id, cluster.Key.X, cluster.Key.Y, batch.Select(d => d.Id).ToArray());
                    foreach (var row in batch) groups[row.Id] = group;
                }
            }
        }
        return rows.Select(r => r with { Group = groups.GetValueOrDefault(r.Id) }).ToArray();
    }

    private static double Seconds(Discovery a, Discovery b) => Math.Abs((a.Evidence!.Time - b.Evidence!.Time).TotalSeconds);

    private static bool Fits(Discovery row, EggSite site, double units)
    {
        if (row.Estimate is { } estimate)
            return estimate.Site == site.Id || estimate.Site == null && double.Hypot(site.X - estimate.X, site.Y - estimate.Y) <= 10 * units;
        double x = site.X - row.X, y = site.Y - row.Y, range = double.Hypot(x, y) / units;
        if (row.Source == "minimap_estimate") return range <= 10;
        if (row.Source != "rim_observer" || range is < 40 or > 195) return false;
        var info = row.Evidence!;
        double u = info.CenterX - .5, v = .5 - info.CenterY;
        return double.Hypot(u, v) >= .27 &&
            Math.Abs(Math.Atan2(x * v - y * u, x * u + y * v)) <= Math.PI / 24;
    }
}
