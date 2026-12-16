using System.Text.Json;
using Apap.Core;

namespace Apap.Games.AzurPromilia;

public enum ReferencePointCategory
{
    Collectible,
    Chest,
    DailyChest,
    Collection,
    KiboPuzzle,
    ExploreChallenge,
    Egg
}

public sealed record ReferencePoint(
    int Id,
    string Name,
    ReferencePointCategory Category,
    CenteredMapPixel CenteredPixel,
    WorldPoint Position,
    double? AltitudeMeters);

public sealed record TrackAnchorChoice(
    ReferencePoint Point,
    double CoverageRatio,
    double MaxDistanceMeters,
    double MeanDistanceMeters);

// External reference table loader & trackable 3D-distance anchor selector (collectibles, exploration points, Kibo eggs).
// Tables are always loaded from external user/workshop data directories, never hardcoded into source.
public static class ReferenceTables
{
    private static readonly (string Key, ReferencePointCategory Category)[] ExplorationCategories =
    [
        ("chest", ReferencePointCategory.Chest),
        ("dailyChest", ReferencePointCategory.DailyChest),
        ("collection", ReferencePointCategory.Collection),
        ("kiboPuzzle", ReferencePointCategory.KiboPuzzle),
        ("exploreChallenge", ReferencePointCategory.ExploreChallenge)
    ];

    public static ReferencePoint[] LoadFromDirectory(string directory, AtlasInfo atlas)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory) || atlas == null) return [];
        string? legacy = MapIdCatalog.ToLegacyId(atlas.Id);
        List<ReferencePoint> all = [];

        string[] collectibleCandidates = legacy is null
            ? [Path.Combine(directory, "collectibles.json")]
            : [Path.Combine(directory, $"collectibles_{legacy}.json"), Path.Combine(directory, "collectibles.json")];
        foreach (string path in collectibleCandidates)
        {
            if (!File.Exists(path)) continue;
            if (TryReadFile(path, out string text) && TryParseCollectiblesJson(text, atlas, out var pts, out _))
                all.AddRange(pts);
            break;
        }

        string explorationPath = Path.Combine(directory, "exploration_points.json");
        if (File.Exists(explorationPath) && TryReadFile(explorationPath, out string expText) &&
            TryParseExplorationJson(expText, atlas, out var expPts, out _))
            all.AddRange(expPts);

        string eggsPath = Path.Combine(directory, "kibo_eggs.json");
        if (File.Exists(eggsPath) && TryReadFile(eggsPath, out string eggText) &&
            TryParseKiboEggsJson(eggText, atlas, out var eggPts, out _))
            all.AddRange(eggPts);

        return [.. all];
    }

    public static bool TryParseCollectiblesJson(
        string json, AtlasInfo atlas, out ReferencePoint[] points, out string? error)
    {
        points = [];
        error = null;
        if (atlas == null || !MapIdCatalog.IsSupported(atlas.Id))
        {
            error = "ref.unsupportedMap";
            return false;
        }
        if (!TryParseRoot(json, out var doc, out error)) return false;
        using (doc)
        {
            if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            {
                error = "ref.missingItems";
                return false;
            }
            points = ReadPoints(items, ReferencePointCategory.Collectible, atlas);
            return true;
        }
    }

    public static bool TryParseExplorationJson(
        string json, AtlasInfo atlas, out ReferencePoint[] points, out string? error)
    {
        points = [];
        error = null;
        if (!TryResolveMapIds(atlas, out string canonical, out string legacy, out error)) return false;
        if (!TryParseRoot(json, out var doc, out error)) return false;
        using (doc)
        {
            if (!TryGetMapNode(doc.RootElement, legacy, canonical, out var mapNode))
            {
                error = "ref.mapMissing";
                return false;
            }
            List<ReferencePoint> list = [];
            foreach (var (key, category) in ExplorationCategories)
            {
                if (mapNode.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array)
                    list.AddRange(ReadPoints(arr, category, atlas));
            }
            points = [.. list];
            return true;
        }
    }

    public static bool TryParseKiboEggsJson(
        string json, AtlasInfo atlas, out ReferencePoint[] points, out string? error)
    {
        points = [];
        error = null;
        if (!TryResolveMapIds(atlas, out string canonical, out string legacy, out error)) return false;
        if (!TryParseRoot(json, out var doc, out error)) return false;
        using (doc)
        {
            if (!TryGetMapNode(doc.RootElement, legacy, canonical, out var mapNode))
            {
                error = "ref.mapMissing";
                return false;
            }
            if (!mapNode.TryGetProperty("fixed_kibo_eggs", out var arr) || arr.ValueKind != JsonValueKind.Array)
            {
                error = "ref.missingEggs";
                return false;
            }
            points = ReadPoints(arr, ReferencePointCategory.Egg, atlas);
            return true;
        }
    }

    // Selects the trackable reference point covering the highest fraction of route samples within maxRangeMeters
    // (tie-breaking by smallest mean distance, then table order).
    public static TrackAnchorChoice? SelectTrackAnchor(
        IReadOnlyList<ReferencePoint>? points,
        IReadOnlyList<WorldPoint>? routePoints,
        double maxRangeMeters = 250.0)
    {
        if (points is null || points.Count == 0 || routePoints is null || routePoints.Count == 0) return null;
        if (!double.IsFinite(maxRangeMeters) || maxRangeMeters < 0)
            throw new ArgumentOutOfRangeException(nameof(maxRangeMeters));

        TrackAnchorChoice? best = null;
        double bestCoverage = -1.0;
        double bestMean = double.PositiveInfinity;
        int n = routePoints.Count;

        foreach (var point in points)
        {
            int inside = 0;
            double sum = 0;
            double max = 0;
            for (int i = 0; i < n; i++)
            {
                double d = point.Position.DistanceTo(routePoints[i]);
                if (d <= maxRangeMeters) inside++;
                sum += d;
                if (d > max) max = d;
            }
            double coverage = (double)inside / n;
            double mean = sum / n;
            if (coverage > bestCoverage || (coverage == bestCoverage && mean < bestMean))
            {
                bestCoverage = coverage;
                bestMean = mean;
                best = new TrackAnchorChoice(point, coverage, max, mean);
            }
        }
        return best;
    }

    private static ReferencePoint[] ReadPoints(JsonElement array, ReferencePointCategory category, AtlasInfo atlas)
    {
        List<ReferencePoint> list = [];
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            if (!TryReadDouble(item, "map_x", out double mx) || !TryReadDouble(item, "map_y", out double my))
                continue;
            double px = mx + atlas.Width * 0.5;
            double py = atlas.Height * 0.5 - my;
            var world = new WorldPoint(px * atlas.MetersPerPixel, py * atlas.MetersPerPixel);
            if (!atlas.Contains(world)) continue;

            int id = item.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.Number &&
                     idProp.TryGetInt32(out int idVal) ? idVal : 0;
            string name = ReadString(item, "name");
            if (name.Length == 0) name = ReadString(item, "label");
            if (name.Length == 0) name = category.ToString();
            double? alt = TryReadDouble(item, "world_y_alt", out double altVal) ? altVal : null;
            list.Add(new ReferencePoint(id, name, category, new CenteredMapPixel(mx, my), world, alt));
        }
        return [.. list];
    }

    private static bool TryResolveMapIds(AtlasInfo? atlas, out string canonical, out string legacy, out string? error)
    {
        canonical = "";
        legacy = "";
        error = null;
        if (atlas == null)
        {
            error = "ref.unsupportedMap";
            return false;
        }
        var c = MapIdCatalog.Normalize(atlas.Id);
        var l = MapIdCatalog.ToLegacyId(atlas.Id);
        if (c is null || l is null)
        {
            error = "ref.unsupportedMap";
            return false;
        }
        canonical = c;
        legacy = l;
        return true;
    }

    private static bool TryParseRoot(string json, out JsonDocument doc, out string? error)
    {
        error = null;
        try
        {
            doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                doc.Dispose();
                doc = null!;
                error = "ref.invalidJson";
                return false;
            }
            return true;
        }
        catch (JsonException)
        {
            doc = null!;
            error = "ref.invalidJson";
            return false;
        }
    }

    private static bool TryGetMapNode(JsonElement root, string legacy, string canonical, out JsonElement node)
    {
        node = default;
        if (!root.TryGetProperty("maps", out var maps) || maps.ValueKind != JsonValueKind.Object) return false;
        if (maps.TryGetProperty(legacy, out node) && node.ValueKind == JsonValueKind.Object) return true;
        if (maps.TryGetProperty(canonical, out node) && node.ValueKind == JsonValueKind.Object) return true;
        return false;
    }

    private static bool TryReadFile(string path, out string content)
    {
        try { content = File.ReadAllText(path); return true; }
        catch (IOException) { content = ""; return false; }
    }

    private static bool TryReadDouble(JsonElement obj, string name, out double value)
    {
        value = 0;
        return obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number &&
               prop.TryGetDouble(out value) && double.IsFinite(value);
    }

    private static string ReadString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? (prop.GetString() ?? "").Trim() : "";
}
