using System.Globalization;
using System.Text.Json;
using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;
using Apap.Plugins.DailyChests;
using Apap.Windows;
using OpenCvSharp;
using static Apap.Plugins.DailyChests.ChestCoordinateTransform;

internal static class F11LocateCheck
{
    public const string Usage = "DailyChestsCheck --locate-f11 <png|directory> [--map <mapId>] [--map-image <atlas.png>] " +
        "[--config <chests.json>] [--data-root <root>] [--near <wx,wy>] [--top <N>] [--visual <directory>]";

    private static Frame Photograph(string path)
    {
        using var image = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Color);
        if (image.Empty()) throw new InvalidDataException("Cannot decode screenshot.");
        int w = image.Width, h = image.Height;
        var bytes = new byte[w * h * 4];
        using var bgra = Mat.FromPixelData(h, w, MatType.CV_8UC4, bytes);
        Cv2.CvtColor(image, bgra, ColorConversionCodes.BGR2BGRA);
        return new Frame(0, 0, 0, w, h, w * 4, bytes, new(0, 0, w, h), CaptureMode.Auto, pooled: false);
    }

    private static double? MiniScale(string root)
    {
        string settings = Path.Combine(root, "settings.json");
        if (!File.Exists(settings)) return null;
        using var doc = JsonDocument.Parse(File.ReadAllBytes(settings));
        if (doc.RootElement.TryGetProperty("miniPixelsPerMeter", out var value) &&
            value.ValueKind == JsonValueKind.Number && value.GetDouble() is > 0)
            return 1 / value.GetDouble();
        return null;
    }

    public static async Task<int> Run(string[] args)
    {
        var options = CheckInput.Options(args, "--map", "--map-image", "--near", "--top", "--visual");
        string root = options["--data-root"];
        if (!int.TryParse(options.GetValueOrDefault("--top", "5"), out int top) || top <= 0)
            throw new ArgumentException("Expected a positive --top count.");
        WorldPoint? near = null;
        if (options.TryGetValue("--near", out var pair))
        {
            if (pair.Split(',') is not [var x, var y] ||
                !double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out double wx) ||
                !double.TryParse(y, NumberStyles.Float, CultureInfo.InvariantCulture, out double wy) ||
                !double.IsFinite(wx) || !double.IsFinite(wy))
                throw new ArgumentException("Expected --near wx,wy in meters.");
            near = new(wx, wy);
        }
        string[] files = Directory.Exists(args[1])
            ? Directory.EnumerateFiles(args[1], "*.png").OrderByDescending(File.GetLastWriteTimeUtc)
                .ThenBy(f => f, StringComparer.OrdinalIgnoreCase).Take(top).ToArray()
            : [args[1]];
        if (files.Length == 0 || !Path.GetExtension(files[0]).Equals(".png", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("No PNG screenshots.");

        string? mapId = options.TryGetValue("--map", out var map) ? NormalizeMapId(map) : null;
        string? configPath = CheckInput.ConfigPath(options, mapId);
        ChestMapPlanConfig? config = configPath == null ? null : ParseMapPlanConfigJson(File.ReadAllText(configPath)).Config;
        mapId ??= config?.MapId;
        if (config != null && config.MapId != mapId) throw new InvalidDataException("Config map ID mismatch.");
        string? image = options.GetValueOrDefault("--map-image");
        AtlasInfo atlas;
        if (mapId != null && (image == null || File.Exists(Path.Combine(root, "maps", mapId, "active.json"))))
        {
            var active = CheckInput.ActiveMap(root, mapId);
            atlas = active.Atlas;
            image ??= active.Image;
        }
        else
        {
            if (image == null) throw new ArgumentException("Specify --map or --map-image.");
            using var reference = Cv2.ImDecode(File.ReadAllBytes(image), ImreadModes.Grayscale);
            if (reference.Empty()) throw new InvalidDataException("Cannot decode atlas.");
            atlas = new AtlasInfo(Id: mapId ?? "", Width: reference.Width, Height: reference.Height);
            Console.WriteLine($"WARN No active atlas. Using image dimensions and default scale {atlas.MetersPerPixel}m/px.");
        }
        if (image == null) throw new InvalidDataException("Missing atlas image.");
        string visual = options.GetValueOrDefault("--visual") ?? CheckInput.Content("visual")
            ?? throw new DirectoryNotFoundException("Missing visual directory.");
        var mesh = mapId == null ? null : NavMeshPack.TryLoadForMap(root, mapId);
        using var locator = new MapLocator(image, atlas.MetersPerPixel, MiniScale(root));
        using var sensor = new GameVision(visual, "zh-CN", GameDevice.ReadTextAsync, null, ocrEngine: "windows");
        int failures = 0;
        foreach (string path in files)
        {
            Console.WriteLine($"file={Path.GetFileName(path)} mapId={mapId ?? "unknown"}");
            try
            {
                using var frame = Photograph(path);
                var scene = await sensor.ObserveAsync(frame, null, null, CancellationToken.None, TeleportRead.None);
                var fix = locator.LocateMini(frame, scene, near);
                Console.WriteLine($"size={frame.Width}x{frame.Height} page={scene.Page} score={fix?.Score:F6} " +
                    $"runnerUp={fix?.RunnerUp:F6} ambiguous={fix?.Ambiguous} cameraDeg={scene.CameraDeg:F1} " +
                    $"flying={scene.Flying} mounted={scene.Mounted}");
                if (fix?.Position is not WorldPoint point || fix.Ambiguous)
                {
                    Console.WriteLine("WARN No unambiguous position. No override generated.");
                    failures++;
                    continue;
                }
                double mx = Math.Round(point.X / atlas.MetersPerPixel - atlas.Width / 2.0, 1);
                double my = Math.Round(atlas.Height / 2.0 - point.Y / atlas.MetersPerPixel, 1);
                double error = point.DistanceTo(MapUnitsToWorld(atlas, mx, my));
                Console.WriteLine($"worldXY=({point.X:F4}, {point.Y:F4}) mapXY=({mx:F1}, {my:F1}) roundTrip={error:F5}m");
                if (!(error < 0.1)) throw new InvalidDataException("Round-trip error >= 0.1m.");
                if (mesh != null)
                {
                    string ground = mesh.TryGroundHeight(atlas, point, out var g) && float.IsFinite(g) ? $"{g:F2}" : "n/a";
                    string obstacle = mesh.TryObstacleHeight(atlas, point, out var o) && float.IsFinite(o) ? $"{o:F2}" : "n/a";
                    Console.WriteLine($"ground={ground} obstacle={obstacle} walkable={mesh.IsWalkable(atlas, point)}");
                }
                else Console.WriteLine("WARN NavMeshPack unavailable.");
                bool reliable = fix.Score >= 0.55;
                if (!reliable)
                {
                    Console.WriteLine("WARN Score below 0.55. No override generated.");
                    failures++;
                }
                if (config != null) Nearest(config, atlas, point, mx, my, reliable);
                else Console.WriteLine("No chest config. Skipping nearby chests.");
            }
            catch (Exception e) when (CheckInput.IsInputError(e))
            {
                Console.Error.WriteLine($"{Path.GetFileName(path)}: {e.Message}");
                failures++;
            }
        }
        return failures == 0 ? 0 : 1;
    }

    private static void Nearest(ChestMapPlanConfig config, AtlasInfo atlas, WorldPoint point,
        double mx, double my, bool reliable)
    {
        var nearest = config.Chests.Select(c => (Chest: c,
            Distance: point.DistanceTo(MapUnitsToWorld(atlas, c.MapUnitX, c.MapUnitY))))
            .OrderBy(p => p.Distance).Take(3).ToArray();
        foreach (var (chest, distance) in nearest)
            Console.WriteLine($"distance={distance:F2}m {CheckInput.ChestText(chest)}");
        if (!reliable || nearest.Length == 0) return;

        string id = nearest[0].Chest.Id;
        var current = config.Overrides?.LastOrDefault(ov => ov.ChestId == id);
        var cave = config.CaveChains?.FirstOrDefault(c => c.Steps.Any(s => s.ChestId == id));
        if (cave != null) Console.WriteLine($"NOTE {cave.Id} uses cave step coordinates. This snippet is for reference only.");
        if (config.ExcludedChestIds?.Contains(id) == true) Console.WriteLine("NOTE Nearest chest is excluded.");
        bool terminal = config.MustEndSegmentChestIds?.Contains(id) == true || current?.UnderCanopy == true ||
            cave?.Steps[^1].ChestId == id;
        var policy = current?.ExitPolicy ?? (terminal ? ChestExitPolicy.SegmentEndTeleport : ChestExitPolicy.InPlaceTakeoff);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            chest_id = id,
            viewpoint_override_map_xy = new[] { mx, my },
            viewpoint_altitude_above_chest_meters = 2.2,
            exit_policy = policy.ToString()
        }));
    }
}
