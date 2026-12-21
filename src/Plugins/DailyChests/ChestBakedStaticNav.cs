using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;
using Apap.Core;
using Apap.Games.AzurPromilia;
using static Apap.Plugins.DailyChests.ChestCoordinateTransform;

namespace Apap.Plugins.DailyChests;

public sealed class ChestBakedStaticNav
{
    public sealed record Chest(double WorldX, double HeightY, double WorldZ, double MapX, double MapY,
        double ViewpointAltitudeAboveChestMeters, bool UnderCanopy, ChestExitPolicy ExitPolicy, double? StandingZ,
        double? TouchdownFloorZ = null, double[]? SafeDismountRadii = null);

    public string MapId { get; }
    public string SourceConfigSha256 { get; }
    public AtlasInfo Atlas { get; }
    private readonly Dictionary<string, double> _teleports = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _caves = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Chest> _chests = new(StringComparer.Ordinal);
    private readonly Dictionary<(double X, double Y), int> _indices = [];
    private readonly (double X, double Y)[] _nodes;
    private readonly Dictionary<(int, int), double> _ceilings = [];
    private readonly Dictionary<string, List<int[]>> _approaches = [];

    public static string ConfigHash(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    public bool MatchesConfig(ReadOnlySpan<byte> bytes) => SourceConfigSha256 == ConfigHash(bytes);
    public static string Revision(AtlasInfo atlas) =>
        string.IsNullOrWhiteSpace(atlas.Revision) || atlas.Revision == "0" ? atlas.Version : atlas.Revision;

    public static ChestBakedStaticNav ParseJson(string json, string expectedMapId)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
        try { return new(doc.RootElement, expectedMapId); }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException)
        {
            throw new JsonException("Invalid baked navigation data.", e);
        }
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new JsonException("Invalid baked navigation data.");
    }

    private static string Text(JsonElement item, string key)
    {
        string? value = item.GetProperty(key).GetString();
        return !string.IsNullOrWhiteSpace(value) ? value : throw new JsonException(key);
    }

    private static double Number(JsonElement item)
    {
        double value = item.GetDouble();
        Require(double.IsFinite(value));
        return value;
    }

    private ChestBakedStaticNav(JsonElement root, string expectedMapId)
    {
        Require(root.GetProperty("schema_version").GetInt32() == 1);
        MapId = NormalizeMapId(Text(root, "map_id"));
        Require(MapId == NormalizeMapId(expectedMapId));
        SourceConfigSha256 = Text(root, "source_config_sha256");
        Require(SourceConfigSha256.Length == 64 && SourceConfigSha256.All(char.IsAsciiHexDigitUpper));
        var a = root.GetProperty("atlas");
        string revision = Text(a, "revision");
        Atlas = new(MapId, revision, a.GetProperty("width").GetInt32(), a.GetProperty("height").GetInt32(),
            Number(a.GetProperty("meters_per_pixel")), Revision: revision);
        Require(Atlas.Width > 0 && Atlas.Height > 0 && Atlas.MetersPerPixel > 0);
        foreach (var tp in root.GetProperty("teleports").EnumerateArray())
            _teleports.Add(Text(tp, "name"), Number(tp.GetProperty("ground_altitude_meters")));
        foreach (var cave in root.GetProperty("caves").EnumerateArray())
            _caves.Add(Text(cave, "id"), Number(cave.GetProperty("entry_elevation_meters")));

        var nodes = root.GetProperty("leg_nodes");
        _nodes = new (double, double)[nodes.GetArrayLength()];
        foreach (var xy in nodes.EnumerateArray())
        {
            Require(xy.GetArrayLength() == 2);
            var point = (Math.Round(Number(xy[0]), 1), Math.Round(Number(xy[1]), 1));
            int index = _indices.Count;
            _indices.Add(point, index);
            _nodes[index] = point;
        }
        foreach (var leg in root.GetProperty("leg_ceilings").EnumerateArray())
        {
            Require(leg.GetArrayLength() == 3);
            int i = leg[0].GetInt32(), j = leg[1].GetInt32();
            Require(0 <= i && i < j && j < _nodes.Length);
            _ceilings.Add((i, j), Number(leg[2]));
        }
        foreach (var row in root.GetProperty("chests").EnumerateArray())
        {
            string id = Text(row, "chest_id");
            var xyz = row.GetProperty("world_xyz");
            var xy = row.GetProperty("viewpoint_map_xy");
            Require(xyz.GetArrayLength() == 3 && xy.GetArrayLength() == 2);
            string policy = Text(row, "exit_policy");
            Require(Enum.IsDefined(typeof(ChestExitPolicy), policy));
            double[]? safeRadii = null;
            if (row.TryGetProperty("safe_dismount_radii", out var sdr) && sdr.ValueKind == JsonValueKind.Array)
            {
                Require(sdr.GetArrayLength() == 8);
                safeRadii = new double[8];
                for (int r = 0; r < 8; r++)
                {
                    double rv = Number(sdr[r]);
                    Require(rv >= 0);
                    safeRadii[r] = rv;
                }
            }
            _chests.Add(id, new(Number(xyz[0]), Number(xyz[1]), Number(xyz[2]), Number(xy[0]), Number(xy[1]),
                Number(row.GetProperty("viewpoint_altitude_above_chest_meters")), row.GetProperty("under_canopy").GetBoolean(),
                Enum.Parse<ChestExitPolicy>(policy), row.TryGetProperty("standing_z_meters", out var z) ? Number(z) : null,
                row.TryGetProperty("touchdown_floor_z", out var tf) && tf.ValueKind == JsonValueKind.Number ? Number(tf) : null,
                safeRadii));
            if (!row.TryGetProperty("approach_viewpoints", out var alternatives)) continue;
            List<int[]> paths = [];
            foreach (var path in alternatives.EnumerateArray())
            {
                int[] indices = [.. path.EnumerateArray().Select(n => n.GetInt32())];
                Require(indices.Length >= 2 && indices.All(i => i >= 0 && i < _nodes.Length));
                Require(!paths.Any(p => p.AsSpan(0, p.Length - 1).SequenceEqual(indices.AsSpan(0, indices.Length - 1))));
                paths.Add(indices);
            }
            _approaches.Add(id, paths);
        }
    }

    public bool TryGetTeleportElevation(string name, out double z) => _teleports.TryGetValue(name, out z);
    public bool TryGetCaveEntryElevation(string id, out double z) => _caves.TryGetValue(id, out z);
    public bool TryGetChest(string id, [NotNullWhen(true)] out Chest? chest) => _chests.TryGetValue(id, out chest);
    public double? TryGetStandingZ(string id) => _chests.GetValueOrDefault(id)?.StandingZ;
    public double? TryGetTouchdownFloorZ(string id) => _chests.GetValueOrDefault(id)?.TouchdownFloorZ;
    public double[]? TryGetSafeDismountRadii(string id) => _chests.GetValueOrDefault(id)?.SafeDismountRadii;

    public static (double X, double Y) MapKey(AtlasInfo atlas, WorldPoint point) =>
        (Math.Round(point.X / atlas.MetersPerPixel - atlas.Width / 2.0, 1),
         Math.Round(atlas.Height / 2.0 - point.Y / atlas.MetersPerPixel, 1));

    private int Find(AtlasInfo atlas, WorldPoint point)
    {
        if (_indices.TryGetValue(MapKey(atlas, point), out int index)) return index;
        int nearest = -1;
        double best = 0.35;
        for (int i = 0; i < _nodes.Length; i++)
        {
            double distance = point.DistanceTo(MapUnitsToWorld(atlas, _nodes[i].X, _nodes[i].Y));
            if (distance <= best) (nearest, best) = (i, distance);
        }
        return nearest;
    }

    // Quantized origins can coincide after different approaches. Match the actual ordered prefix.
    internal WorldPoint? Viewpoint(AtlasInfo atlas, string id, WorldPoint landing,
        IEnumerable<ChestCheckpointSpec> previous)
    {
        if (!TryGetChest(id, out var chest)) return null;
        if (_approaches.TryGetValue(id, out var paths))
        {
            int[] prefix = [Find(atlas, landing), .. previous.OrderBy(c => c.WaypointIndex)
                .Select(c => Find(atlas, c.ViewpointPosition))];
            foreach (var path in paths)
                if (path.AsSpan(0, path.Length - 1).SequenceEqual(prefix))
                    return MapUnitsToWorld(atlas, _nodes[path[^1]].X, _nodes[path[^1]].Y);
        }
        return MapUnitsToWorld(atlas, chest.MapX, chest.MapY);
    }

    public bool TryGetLegTerrainCeiling(AtlasInfo atlas, WorldPoint a, WorldPoint b, out double ceiling)
    {
        int i = Find(atlas, a), j = Find(atlas, b);
        return _ceilings.TryGetValue(i < j ? (i, j) : (j, i), out ceiling);
    }
}
