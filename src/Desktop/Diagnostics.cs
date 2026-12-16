using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Apap.Core;
using Apap.Games.AzurPromilia;
using OpenCvSharp;

namespace Apap.Desktop;

internal sealed class Diagnostics(string home, RecentLog log)
{
    private readonly Lock _gate = new();
    private readonly Queue<byte[]> _thumbs = new(3);
    private long _frameId = -1, _lastPreview, _lastRun, _lastRecord;
    private DateTimeOffset _lastLog;

    public string? Preview(Frame? frame, long run, bool enabled, double fps)
    {
        if (_lastRun != run || !enabled)
        {
            lock (_gate) _thumbs.Clear();
            _frameId = -1;
            _lastRun = run;
        }
        if (!enabled || frame == null || _frameId == frame.Sequence) return null;
        bool busy = fps is > 0 and < 12 || Environment.TickCount64 - frame.CapturedMs > 350;
        if (Environment.TickCount64 - _lastPreview < (busy ? 1800 : 600)) return null;
        _lastPreview = Environment.TickCount64;
        using var raw = Mat.FromPixelData(frame.Height, frame.Width, MatType.CV_8UC4, frame.Pixels, frame.Stride);
        using var small = new Mat();
        int width = Math.Min(frame.Width, 480);
        Cv2.Resize(raw, small, new Size(width, Math.Max(1, width * frame.Height / frame.Width)), 0, 0, InterpolationFlags.Area);
        using var bgr = new Mat();
        Cv2.CvtColor(small, bgr, ColorConversionCodes.BGRA2BGR);
        var jpeg = bgr.ToBytes(".jpg", [new ImageEncodingParam(ImwriteFlags.JpegQuality, 80)]);
        _frameId = frame.Sequence;
        lock (_gate)
        {
            if (_thumbs.Count == 3) _thumbs.Dequeue();
            _thumbs.Enqueue(jpeg);
        }
        return "data:image/jpeg;base64," + Convert.ToBase64String(jpeg);
    }

    public void TraceIfEnabled(bool developer)
    {
        if (!developer || Environment.TickCount64 - _lastRecord < 1500) return;
        _lastRecord = Environment.TickCount64;
        var pending = log.Lines().Where(x => x.Time > _lastLog).ToArray();
        if (pending.Length == 0) return;
        var directory = Directory.CreateDirectory(Path.Combine(home, "diagnostics")).FullName;
        string path = Path.Combine(directory, "events.jsonl");
        if (File.Exists(path) && new FileInfo(path).Length > 1024 * 1024)
        {
            for (int i = 2; i >= 0; i--)
            {
                string previous = i == 0 ? path : path + "." + i;
                if (File.Exists(previous)) File.Move(previous, path + "." + (i + 1), true);
            }
        }
        File.AppendAllLines(path, pending.Select(x => JsonSerializer.Serialize(x, JsonFile.Options)), Encoding.UTF8);
        _lastLog = pending[^1].Time;
    }

    public void Export(string path, int images, RunView task, Settings settings, AtlasInfo atlas,
        DeviceStatus device, string version, object packs, Func<string, string> text)
    {
        LogLine[] lines = log.Lines();
        byte[][] thumbs;
        lock (_gate)
            thumbs = settings.ShowPreview && task.RunId == _lastRun
                ? _thumbs.TakeLast(Math.Clamp(images, 0, 3)).ToArray() : [];
        var body = new
        {
            version, when = DateTimeOffset.Now, atlas, task.RunId, task.State, task.Plugin, task.RouteId,
            task.RouteName, task.GoalCount, task.Live, settings.GameLocale, settings.OcrEngine, settings.Device.Capture,
            settings.Device.Input, settings.MiniPixelsPerMeter, settings.MoveMetersPerSecond,
            settings.TurnPixelsPerDegree, device, packs, lines
        };
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                using (var data = zip.CreateEntry("summary.json").Open())
                    JsonSerializer.Serialize(data, body, new JsonSerializerOptions(JsonFile.Options) { WriteIndented = true });
                using (var writer = new StreamWriter(zip.CreateEntry("status.txt").Open(), Encoding.UTF8))
                {
                    writer.WriteLine($"APAP NEXT {version} · {atlas.Id} {atlas.Version}");
                    string label = task.RouteId == "" ? text(task.RouteName) : task.RouteName;
                    writer.WriteLine($"{label} {task.Live.GoalIndex}/{task.GoalCount}");
                    writer.WriteLine($"{text(task.Live.Page)} {text(task.Live.Overlay)} {text(task.Live.Status)}");
                    foreach (var line in lines) writer.WriteLine($"{line.Time:HH:mm:ss}  {text(line.Key)}  {line.Detail}");
                }
                for (int i = 0; i < thumbs.Length; i++)
                {
                    using var dest = zip.CreateEntry($"preview-{i + 1}.jpg", CompressionLevel.NoCompression).Open();
                    dest.Write(thumbs[i]);
                }
            }
            File.Move(temp, path, true);
            log.Add("storage.export");
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
