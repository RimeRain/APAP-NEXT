using APAPNext.Core.Vision;
using APAPNext.Games.AzurPromilia;
using APAPNext.Windows;
using Perception = APAPNext.Games.AzurPromilia.Perception;
using APAPNext.Games.AzurPromilia.Navigation;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace APAPNext.Desktop;

internal sealed class PoseMonitor(GameWindow game, bool mouseAvailable, WorldMap? selected)
{
    internal sealed record Reading(FrameSnapshot Frame, double X, double Y, double? Bearing, double Score, double? Camera, double? Motion, double UnitsPerPixel, bool Stable,
        bool Native, double SigmaMeters, Perception.TerrainMotion.Velocity? Velocity);
    public Reading? Latest => latest;
    public sealed record Gap(FrameSnapshot Frame, Perception.TerrainMotion.Velocity? Velocity, HeadingVector? Vector);
    public volatile Gap? Missing;
    public string TrackingStatus => message;
    public WorldMap? Map => atlas;
    private sealed record Landing(double X, double Y);
    private Landing? landing;
    public void Seek(double x, double y)
    {
        latest = null;
        Interlocked.Exchange(ref landing, new(x, y));
    }
    public bool CameraAvailable => mouseAvailable && headingAvailable;
    private volatile bool headingAvailable;
    public void ResetCourse() { lock (gate) invalid = true; }
    private readonly object gate = new();
    private long dx, travel;
    private bool invalid;
    public void OnMouse(int? delta)
    {
        lock (gate)
        {
            invalid |= !delta.HasValue;
            dx += delta ?? 0;
            travel += Math.Abs((long)(delta ?? 0));
        }
    }
    private volatile Reading? latest;
    private volatile string message = "等待定位";
    private volatile WorldMap? atlas;
    private TaskCompletionSource<string?>? requested;
    public volatile bool Calibrating;
    public volatile MapAnchor? Absolute;
    private volatile byte[]? headingModel;
    // A separate session lets water guidance sample the latest capture even during a slow atlas search.
    public ArrowHeading CreateWaterHeading() => new(headingModel ?? throw new InvalidDataException("分段飞行缺少箭头模型"));
    public byte[]? Atlas => atlas?.PreviewJpeg;
    public Task<string?> Anchor()
    {
        var request = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        return (Interlocked.CompareExchange(ref requested, request, null) ?? request).Task;
    }

    public object Snapshot()
    {
        var pose = latest;
        if (pose is { Stable: false }) pose = null;
        if (pose != null && Stopwatch.GetElapsedTime(pose.Frame.ReceivedAt).TotalMilliseconds > 500) pose = null;
        return new { message, ready = atlas != null, mapId = atlas?.Id, x = pose?.X, y = pose?.Y, bearing = pose?.Bearing,
            camera = pose?.Camera, motion = pose?.Motion, score = pose?.Score };
    }

    public async Task RunAsync(FrameSlot slot, CancellationToken token)
    {
        MinimapTracker? tracker = null;
        try
        {
            var map = selected ?? WorldMap.Load();
            var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "APAP-Next", "data");
            var defaultMask = Path.Combine(dataDir, "maps", "bigmap_arrow_south_mask.png");
            var maskPath = Environment.GetEnvironmentVariable("APAP_ARROW_MASK")
                ?? (File.Exists(defaultMask) ? defaultMask : null);
            byte[]? mask = null;
            string maskError = "未配置 APAP_ARROW_MASK";
            if (!string.IsNullOrEmpty(maskPath))
            {
                try { mask = WorldMap.Verified(maskPath, "62EC4B9211472207E75FF9C2B61BBBBD3612A9A242C7ED5741E895AAE7B4800B"); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                { maskError = ex.Message; }
            }
            var defaultModel = Path.Combine(dataDir, "arrow.onnx");
            var model = Environment.GetEnvironmentVariable("APAP_ARROW_ONNX")
                ?? (File.Exists(defaultModel) ? defaultModel : null);
            var course = new CameraCourse(map.UnitsPerMeter, Sensitivity.Load().Ppd);
            headingModel = string.IsNullOrEmpty(model) ? null : File.ReadAllBytes(model);
            using var heading = headingModel == null ? null : new ArrowHeading(headingModel);
            headingAvailable = heading != null;
            bool tracking = false;
            void StartAt(double x, double y)
            {
                if (tracker == null) tracker = new(map, x, y);
                else tracker.Reanchor(x, y);
                tracking = true;
            }
            var seed = map.Seed?.Split(',');
            if (seed?.Length == 2) StartAt(double.Parse(seed[0], CultureInfo.InvariantCulture), double.Parse(seed[1], CultureInfo.InvariantCulture));
            atlas = map;
            message = "打开大地图后点击标定";
            var stability = new FixStability();
            long? previous = null;
            long waitUntil = 0;
            using var cadence = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
            while (await cadence.WaitForNextTickAsync(token))
            {
                if (slot.Latest is not { } frame || previous >= frame.ReceivedAt || Stopwatch.GetElapsedTime(frame.ReceivedAt).TotalMilliseconds > 250) continue;
                previous = frame.ReceivedAt;
                if (Interlocked.Exchange(ref landing, null) is { } seedFix)
                {
                    stability.Reset();
                    Missing = null;
                    latest = null;
                    course.Reset();
                    StartAt(seedFix.X, seedFix.Y);
                    waitUntil = Stopwatch.GetTimestamp() + 20 * Stopwatch.Frequency;
                }
                if (Interlocked.Exchange(ref requested, null) is { } request)
                {
                    stability.Reset();
                    Missing = null;
                    latest = null;
                    course.Reset();
                    tracking = false;
                    Absolute = null;
                    message = "标定中，请保持大地图静止";
                    try
                    {
                        if (mask == null) throw new InvalidDataException(maskError);
                        var arrow = BigMapArrow.Find(frame, mask);
                        if (arrow is not { Unique: true }) throw new InvalidDataException("请确认黄色箭头可见，重新标定");
                        var registration = BigMapRegistrar.Register(frame, map);
                        var anchor = registration.ToWorld(arrow.X, arrow.Y);
                        // Typical inlier residual plus a three-pixel allowance for the arrow centre.
                        Absolute = new(map.Id, frame.ReceivedAt, anchor.X, anchor.Y,
                            registration.MedianResidualWorld + 3 * registration.A);
                        StartAt(anchor.X, anchor.Y);
                        waitUntil = Stopwatch.GetTimestamp() + 20 * Stopwatch.Frequency;
                        message = "标定成功，请在 20 秒内返回主界面";
                        request.TrySetResult(null);
                    }
                    catch (InvalidDataException ex) { message = ex.Message; request.TrySetResult(message); }
                    finally { request.TrySetResult("大地图定位异常"); }
                    continue;
                }
                if (!tracking || tracker == null) continue;
                if (waitUntil != 0 && Stopwatch.GetTimestamp() > waitUntil)
                {
                    message = "等待主界面超时，请重新标定";
                    tracking = false;
                    continue;
                }
                var fix = tracker.Track(frame, awaitingHud: waitUntil != 0);
                if (fix == null)
                {
                    stability.Reset();
                    Missing = waitUntil == 0 ? new(frame, tracker.Velocity, heading?.ReadHud(frame)) : null;
                    latest = null;
                    message = "小地图复核 · " + tracker.Diagnostic;
                    if (tracker.NeedsAnchor)
                    {
                        message = "失锁 · " + tracker.Diagnostic;
                        tracking = false;
                    }
                    continue;
                }
                Missing = null;
                waitUntil = 0;
                var vector = heading?.Read(frame, fix);
                double time = frame.ReceivedAt / (double)Stopwatch.Frequency;
                bool active = game.Foreground && mouseAvailable;
                lock (gate)
                {
                    if (invalid || !active) course.Reset(clearMotion: false);
                    else course.Mouse(time, dx, travel);
                    dx = travel = 0;
                    invalid = false;
                }
                bool forward = active && !ForegroundInput.IsDown(1) && !ForegroundInput.IsDown(2) &&
                    ForegroundInput.IsDown(0x57) && !ForegroundInput.IsDown(0x41) &&
                    !ForegroundInput.IsDown(0x53) && !ForegroundInput.IsDown(0x44);
                course.Observe(time, fix, vector, forward, Calibrating);
                latest = new(frame, fix.X, fix.Y, vector?.Bearing, fix.Score, course.Camera, course.Motion, tracker.UnitsPerPixel(fix, frame.Content.Height), stability.Add(frame.ReceivedAt),
                    fix.Native, fix.SigmaMeters, tracker.Velocity);
                message = !mouseAvailable ? "鼠标观测不可用" : course.Camera == null && heading != null ? "镜头待稳定直行校正" : fix.Native ? tracker.Diagnostic : "小地图跟踪中 · 模板";
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (InvalidDataException ex) { message = ex.Message; }
        catch (Exception ex) { message = $"定位不可用：{ex.GetType().Name}"; }
        finally { tracker?.Dispose(); latest = null; }
    }
}
