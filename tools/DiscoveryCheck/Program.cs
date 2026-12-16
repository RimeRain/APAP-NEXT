using Apap.Core;
using Apap.Windows;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;
using OpenCvSharp;
using System.Globalization;
using System.Text.Json;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
string? Option(string key)
{
    int i = Array.IndexOf(args, key);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}
double Scale(string key, double fallback)
{
    if (Option(key) is not { } text) return fallback;
    if (!double.TryParse(text, out double n) || !double.IsFinite(n) || n <= 0) throw new ArgumentException(key);
    return n;
}

static void Emit(object obj) => Console.WriteLine(JsonSerializer.Serialize(obj, JsonSerializerOptions.Web));

static IEnumerable<string> Files(string input)
{
    if (input == "-")
    {
        while (Console.ReadLine() is { } line)
            if (!string.IsNullOrWhiteSpace(line)) yield return line;
    }
    else if (Directory.Exists(input))
    {
        foreach (string file in Directory.EnumerateFiles(input).Order(StringComparer.OrdinalIgnoreCase))
            if (Path.GetExtension(file).ToLowerInvariant() is ".png" or ".bmp" or ".jpeg" or ".jpg")
                yield return file;
    }
    else yield return input;
}

static Frame Read(string path, long sequence, long ms)
{
    using var mat = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Color);
    if (mat.Empty()) throw new InvalidDataException("Invalid screenshot");
    var bytes = new byte[checked(mat.Width * mat.Height * 4)];
    using var dest = Mat.FromPixelData(mat.Height, mat.Width, MatType.CV_8UC4, bytes);
    Cv2.CvtColor(mat, dest, ColorConversionCodes.BGR2BGRA);
    return new Frame(0, sequence, ms, mat.Width, mat.Height, mat.Width * 4, bytes,
        new PixelRect(0, 0, mat.Width, mat.Height), CaptureMode.Auto, pooled: false);
}

try
{
    string root = Option("--models") ?? Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "APAP-NEXT", "models");
    if (Option("--calibrate") is { } list)
    {
        Emit(new { bytes = Calibration.Create(list, root) });
        return 0;
    }

    string visual = Option("--visual") ?? "content/games/azur-promilia/visual";
    using var detector = DiscoveryVision.Open(root, visual) ?? throw new InvalidDataException("Missing or invalid profile-v1.bin");
    Console.Error.WriteLine(detector.UsesBundledProfile ? "Discovery profile: bundled" : "Discovery profile: local");
    if (Option("--archive") is { } archive)
    {
        bool valid = true;
        foreach (var check in DiscoveryArchive.Inspect(archive, detector))
        {
            Emit(check);
            valid &= check.Valid;
        }
        return valid ? 0 : 1;
    }
    string input = Option("--input") ?? throw new ArgumentException("--input required");
    bool crop = args.Contains("--crop");
    if (args.Contains("--interval-ms") || args.Contains("--review"))
        throw new ArgumentException("Use --archive for review of recorded observations.");
    double scale = Scale("--mini-meters-per-pixel", .5845);
    var atlas = new AtlasInfo(Option("--map-id") ?? "local", MetersPerPixel: Scale("--meters-per-pixel", .256348));
    using var locator = Option("--map") is { } map ? new MapLocator(map, atlas.MetersPerPixel, scale) : null;
    using var sensor = crop ? null : new GameVision(visual, Option("--locale") ?? "zh-CN", GameDevice.ReadTextAsync, root);
    long index = 0;
    foreach (var path in Files(input))
    {
        using var frame = Read(path, ++index, new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds());
        Scene? scene = null;
        PixelRect? region = null;
        if (crop)
        {
            int d = checked((int)Scale("--diameter", Math.Min(frame.Width, frame.Height)));
            if (d < 2 || d > Math.Min(frame.Width, frame.Height)) throw new ArgumentException("--diameter");
            region = new((frame.Width - d) / 2, (frame.Height - d) / 2, d, d);
        }
        else
        {
            scene = await sensor!.ObserveAsync(frame, null, null, CancellationToken.None);
            if (scene is { Page: "ap.world", Overlay: null, InCombat: false }) region = scene.MiniMap;
        }
        MiniFix? player = region is { } r ? locator?.LocateMini(frame, r, null) : null;
        IconHit[] hits = region is { } area ? detector.Observe(frame, area, crop) : [];
        Emit(new { index, file = Path.GetFileName(path), page = scene?.Page, map = atlas.Id, player, hits });
    }
    if (index == 0) throw new InvalidDataException("No images");
    return 0;
}
catch (Exception ex) when (ex is ArgumentException or InvalidDataException or IOException or UnauthorizedAccessException
    or OpenCVException or JsonException or OverflowException or InvalidOperationException)
{
    Emit(new { error = ex.Message });
    return 1;
}
