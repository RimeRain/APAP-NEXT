using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using APAPNext.Core.Screen;
using APAPNext.Core.Storage;
using System.Runtime.InteropServices;
using APAPNext.Core.Vision;
using APAPNext.Games.AzurPromilia.Combat;
using APAPNext.Games.AzurPromilia.Flight;
using APAPNext.Games.AzurPromilia.Navigation;
using OpenCvSharp;

namespace APAPNext.Games.AzurPromilia.Perception;

public sealed class TaskVision : IDisposable
{
    public ScreenModel Screens { get; private set; } = new();
    public PageGraph? Graph { get; private set; }
    private readonly Dictionary<string, Mat> templates = [];
    private RoiOcr? ocr, rangeReader;
    private Task<int?>? pendingRange;
    private LockOnReticleDetector? reticle;
    private SpecialKiboClassifier? minimap, world;
    public bool CanScan => minimap != null || world != null;
    public string Notice { get; private set; } = "";

    public void Load(string root, Viewport area, string? destination, RouteSchema[] routes, bool needsRotation)
    {
        var folder = Path.Combine(root, "templates");
        var locale = Environment.GetEnvironmentVariable("APAP_LOCALE") ?? "zh-CN";
        try { Screens = ScreenModel.Load(folder, locale); }
        catch (Exception ex) { throw new InvalidDataException("请检查 templates 下的 screens.json 和模板图片", ex); }
        var needed = new HashSet<string>();
        if (destination is { } target)
        {
            bool Base(string name) => Screens.Pages.TryGetValue(name, out var p) && p.Layer == ScreenLayer.BasePage;
            if (!Base(target)) throw new InvalidDataException("目标页面未定义或不是基础页");
            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
                Converters = { new JsonStringEnumConverter<PageAction>(allowIntegerValues: false),
                    new JsonStringEnumConverter<PagePermission>(allowIntegerValues: false) }
            };
            var edges = JsonSerializer.Deserialize<PageEdge[]>(File.ReadAllText(Path.Combine(folder, "edges.json")), options);
            if (edges is not { Length: > 0 }) throw new InvalidDataException("页面图为空");
            foreach (var e in edges)
            {
                if (!Base(e.From) || !Base(e.To) || e.Action == PageAction.Click &&
                    Screens.Pages[e.From].Interactions?.ContainsKey(e.Target!) != true ||
                    e.Action == PageAction.Shortcut && e.Target is not ([>= 'A' and <= 'Z'] or "Esc"))
                    throw new InvalidDataException("页面图的页面、快捷键或点击区域无效");
            }
            Graph = new(edges);
            foreach (var p in Screens.Pages.Values) needed.UnionWith(p.Required.Concat(p.Excluded ?? []));
            if (Screens.Features.ContainsKey("overlay")) needed.Add("overlay");
        }
        else
        {
            var steps = routes.SelectMany(r => r.Steps).ToArray();
            foreach (var h in steps.OfType<VerticalHold>())
            {
                needed.Add(h.Direction == VerticalDirection.Up ? "ascending" : "descending");
                needed.Add("cruise");
            }
            if (steps.Any(s => s is Teleport)) needed.UnionWith(["map", "teleport"]);
            // A scan-only route never loads combat features. This applies to all HUD consumers,
            // including takeoff, calibration, obstacle recovery and segmented flight.
            if ((routes.Length == 0 || needsRotation) && Screens.Features.ContainsKey("combat")) needed.Add("combat");
            foreach (var key in new[] { "overlay", "ground", "airborne", "mounted", "map" })
                if (Screens.Features.ContainsKey(key)) needed.Add(key);
            if (needsRotation)
            {
                var star = Path.Combine(folder, "common", "lockon_star_tpl.png");
                if (File.Exists(star))
                {
                    try { reticle = new(star, area.Height / 1080d); }
                    catch (Exception ex) { throw new InvalidDataException("锁定准星模板无效：lockon_star_tpl.png", ex); }
                }
                else throw new InvalidDataException("排招需要 templates/common/lockon_star_tpl.png");
            }
            if (routes.Length > 0)
            {
                var models = Path.Combine(root, "models");
                var primary = Path.Combine(root, "special_kibo.onnx");
                minimap = LoadIcon(File.Exists(primary) ? primary : Path.Combine(models, "special_kibo_cnn.onnx"), false);
                world = LoadIcon(Path.Combine(models, "world_buoy_cnn.onnx"), true);
            }
        }
        foreach (var key in needed)
        {
            if (!Screens.Features.TryGetValue(key, out var f)) throw new InvalidDataException($"screens.json 缺少特征：{key}");
            if (f.Template != null)
            {
                var image = templates[key] = Cv2.ImRead(f.Template, ImreadModes.Grayscale);
                var roi = Region(area, f.Area);
                if (image.Empty() || image.Width > roi.Width || image.Height > roi.Height)
                    throw new InvalidDataException($"模板尺寸无效：{key}");
                Cv2.MeanStdDev(image, out _, out Scalar deviation);
                if (deviation.Val0 < 1) throw new InvalidDataException($"模板对比度不足：{key}");
            }
            if (f.Include?.Length > 0 || key == "cruise")
            {
                if (f.Area.Width * f.Area.Height > .5) throw new InvalidDataException($"文字区域超过半屏：{key}");
                try { ocr ??= new(); }
                catch (Exception ex) { throw new InvalidDataException("OCR 初始化失败：" + ex.GetType().Name + " · " + ex.Message, ex); }
            }
            else if (f.Template == null) throw new InvalidDataException($"特征缺少模板或文字：{key}");
        }
        features = needed;
    }

    // During map transitions there is no trusted minimap fix. Absence of flight
    // controls alone cannot distinguish ground from a map, loading screen or fade.
    public bool WorldReady(FrameSnapshot frame, CancellationToken token)
    {
        var hits = Read(frame, token, out _, hud: true, departure: true);
        if (hits.Overlaps(["combat", "overlay"]) || Locked(frame)) return false;
        return hits.Overlaps(["flightControls", "mounted"]) ||
            Read(frame, token, out _, only: "ground").Contains("ground");
    }

    public AdventureMap ReadMap(FrameSnapshot frame, CancellationToken token) =>
        AdventureMap.Read(ocr ??= new RoiOcr(), frame, token);

    public int? ReadSpeed(RoiOcr reader, FrameSnapshot frame, CancellationToken token)
    {
        if (!Screens.Features.TryGetValue("cruise", out var feature)) return null;
        foreach (var line in reader.Read(frame, Region(frame.Content, feature.Area), token))
            if (line.Confidence >= .85 && int.TryParse(line.Text, out int n) && n is >= 300 and <= 2500) return n;
        return null;
    }

    private HashSet<string> features = [];
    private static Rect Region(Viewport area, ScreenArea a) => new((int)(a.X * area.Width), (int)(a.Y * area.Height),
        Math.Max(1, (int)(a.Width * area.Width)), Math.Max(1, (int)(a.Height * area.Height)));

    private static Mat Crop(FrameSnapshot frame, Rect rect)
    {
        if (!MemoryMarshal.TryGetArray(frame.Bgra, out var pixels) || pixels.Array == null ||
            rect.X < 0 || rect.Y < 0 || rect.Right > frame.Stride / 4 || rect.Bottom > frame.Bgra.Length / frame.Stride)
            throw new InvalidDataException("Invalid frame region");
        // SubMat views must retain their pixels even when the capture slot is replaced during inference.
        var image = new Mat(rect.Height, rect.Width, MatType.CV_8UC4);
        try
        {
            int rowBytes = checked(rect.Width * 4);
            int start = pixels.Offset + rect.Y * frame.Stride + rect.X * 4;
            if (frame.Stride == rowBytes)
                Marshal.Copy(pixels.Array, start, image.Data, checked(rowBytes * rect.Height));
            else
                for (int i = 0; i < rect.Height; i++)
                    Marshal.Copy(pixels.Array, start + i * frame.Stride, image.Ptr(i), rowBytes);
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    public static Mat ContentImage(FrameSnapshot frame)
    {
        var a = frame.Content;
        return Crop(frame, new(a.Left, a.Top, a.Width, a.Height));
    }

    public static byte[] Jpeg(FrameSnapshot frame, Viewport client)
    {
        using var image = Crop(frame, new(client.Left, client.Top, client.Width, client.Height));
        return image.ImEncode(".jpg");
    }

    public HashSet<string> Read(FrameSnapshot frame, CancellationToken token, out int? cruise,
        bool hud = false, VerticalHold? vertical = null, bool needSpeed = false, string? only = null, bool departure = false)
    {
        cruise = null;
        var area = frame.Content;
        var hits = new HashSet<string>();
        var pixels = hud ? FlightPixelDetector.Detect(frame) : FlightPosture.Unknown;
        if (pixels == FlightPosture.Airborne)
        {
            hits.Add("airborne");
            // The two visible keycaps are control availability, not proof of an executed hold.
            hits.Add("flightControls");
        }
        foreach (var key in features)
        {
            token.ThrowIfCancellationRequested();
            if (only != null && key != only) continue;
            // Departure has a live minimap fix. Full ground/air OCR on this machine takes
            // longer than the 200 ms input budget. Keep combat, overlay and mount checks.
            if (hud && departure && pixels != FlightPosture.Unknown &&
                key is "ground" or "airborne" or "ascending" or "descending") continue;
            if (hud && (key is "map" or "teleport" ||
                pixels == FlightPosture.Airborne && key is "airborne" or "mounted" or "ground" or "ascending" or "descending" ||
                key == "cruise" && !needSpeed || needSpeed && key is "ascending" or "descending" ||
                key == "ascending" && vertical?.Direction != VerticalDirection.Up ||
                key == "descending" && vertical?.Direction != VerticalDirection.Down)) continue;
            var f = Screens.Features[key];
            var roi = Region(area, f.Area);
            if (key == "cruise")
            {
                cruise = ReadSpeed(ocr!, frame, token);
                continue;
            }
            using var patch = Crop(frame, new(area.Left + roi.X, area.Top + roi.Y, roi.Width, roi.Height));
            if (templates.TryGetValue(key, out var template))
            {
                using var gray = new Mat();
                using var scores = new Mat();
                Cv2.CvtColor(patch, gray, ColorConversionCodes.BGRA2GRAY);
                Cv2.MatchTemplate(gray, template, scores, TemplateMatchModes.CCoeffNormed);
                Cv2.MinMaxLoc(scores, out _, out double max, out _, out _);
                if (!(max >= .88)) continue;
            }
            if (f.Include?.Length > 0)
            {
                var text = string.Join(' ', ocr!.Read(frame, roi, token).Where(l => l.Confidence >= .8).Select(l => l.Text));
                if (!f.MatchesText(text, Cv2.Mean(patch).Val2 > 150)) continue;
            }
            hits.Add(key);
        }
        if (pixels == FlightPosture.Ground && !hits.Contains("airborne")) hits.Add("ground");
        return hits;
    }

    public static (double X, double Y)? ButtonCenter(IEnumerable<OcrLine> lines, ScreenFeature feature, Viewport area)
    {
        // OCR boxes are relative to content, not the search rectangle or window.
        var matches = lines.Where(line => line.Confidence >= .8 &&
                feature.MatchesText(string.Concat(line.Text.Where(c => !char.IsWhiteSpace(c))), true))
            .Select(line => (X: (line.Bounds.X + line.Bounds.Width / 2d) / area.Width,
                Y: (line.Bounds.Y + line.Bounds.Height / 2d) / area.Height))
            .Where(p => p.X is >= .76 and <= .971 && p.Y is >= .87 and <= .98).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    public (double X, double Y)? TeleportButton(FrameSnapshot frame, CancellationToken token)
    {
        var feature = Screens.Features["teleport"];
        if (feature.Template != null || feature.RequireHighlight)
        {
            if (!Read(frame, token, out _, only: "teleport").Contains("teleport")) return null;
            if (feature.Include is not { Length: > 0 })
                return (feature.Area.X + feature.Area.Width / 2, feature.Area.Y + feature.Area.Height / 2);
        }
        var area = frame.Content;
        var lines = ocr!.Read(frame, Region(area, new(.74, .86, .24, .13)), token);
        return ButtonCenter(lines, feature, area);
    }

    public (double X, double Y)? TeleportOption(FrameSnapshot frame, string tpId, CancellationToken token)
    {
        if (ocr == null) return null;
        int split = tpId.IndexOf(' ');
        if (split <= 0 || !int.TryParse(tpId[..split], out _)) return null;
        string label = tpId[(split + 1)..].Split('·')[0];
        if (label.Length < 2) return null;
        var a = frame.Content;
        var lines = ocr.Read(frame, Region(a, new(.55, .32, .28, .42)), token)
            .Where(l => l.Confidence >= .8).ToArray();
        var matches = lines.Where(l => l.Text.Contains(label, StringComparison.Ordinal)).ToArray();
        if (lines.Length < 2 || matches.Length != 1) return null;
        var b = matches[0].Bounds;
        return ((b.X + b.Width / 2d) / a.Width, (b.Y + b.Height / 2d) / a.Height);
    }

    public bool Locked(FrameSnapshot frame)
    {
        if (reticle == null) return false;
        var a = frame.Content;
        using var center = Crop(frame, new(a.Left + a.Width / 3, a.Top + a.Height / 3, a.Width / 3, a.Height / 3));
        return reticle.Matches(center);
    }

    private SpecialKiboClassifier? LoadIcon(string path, bool isWorld)
    {
        if (File.Exists(path))
        {
            try
            {
                var model = new SpecialKiboClassifier(path);
                if (model.IsWorld == isWorld) return model;
                model.Dispose();
            }
            catch (Exception ex) when (ex is InvalidDataException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException or IOException)
            {
                Notice += ex.GetType().Name + " ";
            }
        }
        Notice += $"未加载 {Path.GetFileName(path)}。";
        return null;
    }

    public static int? UniqueRange(IEnumerable<OcrLine> lines)
    {
        var values = lines.Where(l => l.Confidence >= .8).Select(l =>
            System.Text.RegularExpressions.Regex.Match(l.Text.Trim(), @"^([1-9][0-9]{0,2})\s*[mM]$"))
            .Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value)).Take(2).ToArray();
        return values.Length == 1 ? values[0] : null;
    }

    private Task<int?>? ReadDistance(FrameSnapshot frame, IconObservation icon, CancellationToken token)
    {
        if (pendingRange is { IsCompleted: false }) return null;
        if (pendingRange is { IsFaulted: true }) pendingRange.GetAwaiter().GetResult();
        var a = frame.Content;
        double scale = a.Height / 1080d;
        var roi = new Rect(icon.Pixel.X - (int)(54 * scale), icon.Pixel.Y + (int)(8 * scale),
            (int)(108 * scale), (int)(56 * scale));
        if (roi.X < 0 || roi.Y < 0 || roi.Right > a.Width || roi.Bottom > a.Height) return null;
        return pendingRange = Task.Run<int?>(() =>
        {
            try
            {
                rangeReader ??= new RoiOcr();
                return UniqueRange(rangeReader.Read(frame, roi, token));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or OpenCVException or
                Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
            {
                Notice = "浮标距离不可用 · " + ex.GetType().Name;
                return null;
            }
        });
    }

    public Discovery[] Scan(DiscoveryTracker tracker, bool reliable, long ms, FrameSnapshot frame, double x, double y, double unitsPerPixel,
        string map, long runId, CancellationToken token, double? altitude = null)
    {
        token.ThrowIfCancellationRequested();
        if (!CanScan || System.Diagnostics.Stopwatch.GetElapsedTime(frame.ReceivedAt).TotalMilliseconds > 200) return [];
        // The snapshot owns immutable BGRA memory until this scan returns. Never let a Mat escape the scope.
        using var backing = MemoryMarshal.TryGetArray(frame.Bgra, out var bytes) && bytes.Offset == 0 && bytes.Array != null
            ? Mat.FromPixelData(frame.Bgra.Length / frame.Stride, frame.Stride / 4, MatType.CV_8UC4, bytes.Array, frame.Stride)
            : null;
        var a = frame.Content;
        using var image = backing == null ? ContentImage(frame) : backing.SubMat(new Rect(a.Left, a.Top, a.Width, a.Height));
        var hits = IconScanner.Scan(image, minimap, world, x, y, unitsPerPixel, map, $"{runId}:{frame.ReceivedAt}", token);
        token.ThrowIfCancellationRequested();
        return tracker.Update(hits, ms, image, reliable, icon => ReadDistance(frame, icon, token), altitude);
    }

    public void Dispose()
    {
        foreach (var image in templates.Values) image.Dispose();
        pendingRange?.GetAwaiter().GetResult();
        rangeReader?.Dispose();
        ocr?.Dispose();
        reticle?.Dispose();
        minimap?.Dispose();
        world?.Dispose();
    }
}
