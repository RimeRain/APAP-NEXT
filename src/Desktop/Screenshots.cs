using System.Text.Json;
using System.Threading.Channels;
using Apap.Games.AzurPromilia;
using System.Windows.Media.Imaging;

namespace Apap.Desktop;

internal sealed partial class Workbench
{
    private sealed record ShotResult(int Sequence, string? File, string? Error);
    private sealed record FeedbackMarkResult(int Sequence, string? File, bool Complete = true, string? Reason = null);
    private sealed record QuickCaptureItem(
        int Index,
        DateTimeOffset CapturedAt,
        Frame? Frame,
        RunView State,
        DeviceStatus Device,
        double? FlightSpeed,
        Settings Settings,
        RecentLog.Snapshot Snapshot,
        string MapId, object Packs, object? Chests);

    private sealed record AnomalyMarkItem(
        int Index,
        DateTimeOffset CapturedAt,
        Frame? Frame,
        RunView State,
        double? FlightSpeed,
        bool DeveloperMode);

    private volatile ShotResult _shot = new(0, null, null);
    private volatile FeedbackMarkResult _feedbackMark = new(0, null, false);
    internal static string ExportsAt(string root) => Path.Combine(root, "records", "exports");
    private string ExportFolder => ExportsAt(_root);
    private int _savingShot;
    private int _quickCaptureIndex;
    private int _anomalyMarkIndex;
    private readonly CancellationTokenSource _shotStop = new();
    private readonly Channel<QuickCaptureItem> _quickCaptures = Channel.CreateBounded<QuickCaptureItem>(
        new BoundedChannelOptions(1) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest },
        // The latest boundary includes all preceding marks. Never queue an unbounded number of HD frames.
        superseded => superseded.Frame?.Dispose());
    private readonly Channel<AnomalyMarkItem> _anomalyMarks = Channel.CreateBounded<AnomalyMarkItem>(
        new BoundedChannelOptions(16) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest },
        superseded => superseded.Frame?.Dispose());
    private Task _quickCaptureWriter = Task.CompletedTask;
    private Task _anomalyMarkWriter = Task.CompletedTask;
    internal static string ScreenshotsAt(string root) => Path.Combine(root, "screenshots");
    private string ShotFolder => ScreenshotsAt(_root);
    private string QuickCaptureRoot => ResolveQuickCaptureRoot();

    private string ResolveQuickCaptureRoot()
    {
        string? envDir = Environment.GetEnvironmentVariable("APAP_CAPTURE_DIR");
        if (!string.IsNullOrWhiteSpace(envDir)) return envDir;

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int depth = 0; depth < 10 && dir != null; depth++, dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "StarPilot", "captures");
            if (Directory.Exists(candidate))
                return Path.Combine(candidate, "f11_daily_chests");
        }
        return Path.Combine(_root, "daily-chests", "captures");
    }

    private void StartQuickCaptureWriter()
    {
        _quickCaptureWriter = Task.Run(RunQuickCaptureWriterAsync);
        _anomalyMarkWriter = Task.Run(RunAnomalyMarkWriterAsync);
    }

    private void StopQuickCaptureWriter()
    {
        _quickCaptures.Writer.TryComplete();
        _anomalyMarks.Writer.TryComplete();
    }

    private void ScreenshotShortcut()
    {
        // The input thread only queues work. Encoding and disk I/O never delay key releases.
        ThreadPool.QueueUserWorkItem(_ => SaveScreenshot());
    }

    private void QuickCaptureShortcut() => Emergency(true);

    private void AnomalyMarkShortcut()
    {
        // Non-blocking backslash/pipe (VK_OEM_5) marker: captures into the in-memory diagnostic ring
        // (and raw PNG + manifest in developer mode) without interrupting the active task or clashing with F11.
        if (_shotStop.IsCancellationRequested) return;
        int index = Interlocked.Increment(ref _anomalyMarkIndex);
        var now = DateTimeOffset.Now;
        var state = _engine.View();
        double? speed = _flightSpeed.Estimate == null ? null : _flightSpeed.Effective(Environment.TickCount64);
        var live = _device.Acquire();
        if (!_anomalyMarks.Writer.TryWrite(new(index, now, live, state, speed, _settings.Developer)))
            live?.Dispose();
    }

    private async Task RunAnomalyMarkWriterAsync()
    {
        var cancel = _shotStop.Token;
        await foreach (var item in _anomalyMarks.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            Frame? frame = item.Frame;
            try
            {
                frame ??= _device.CaptureOnce(_settings.Device, cancel);
                var atlas = ResolveDiagnosticAtlas(item.State);
                var shot = Diagnostics.EncodeIncident("user_mark", "backslash", item.CapturedAt,
                    frame, item.State, atlas, item.FlightSpeed);
                _diagnostics.RecordIncident(shot);
                if (item.DeveloperMode)
                    WriteQuickCapture(item.Index, item.CapturedAt, item.State, frame, shot, "mark", cancel);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _log.Add("diagnostics.markFailed", ex.GetType().Name);
            }
            finally { frame?.Dispose(); }
        }
    }

    private void TriggerFeedbackCapture(DateTimeOffset now, RunView state, Frame? live, DeviceStatus device)
    {
        int index = Interlocked.Increment(ref _quickCaptureIndex);
        double? speed = _flightSpeed.Estimate == null ? null : _flightSpeed.Effective(Environment.TickCount64);
        _log.Add("diagnostics.mark", $"{now:O} run={state.RunId} plugin={state.Plugin} goal={state.Live.GoalIndex}");
        if (!_quickCaptures.Writer.TryWrite(new(index, now, live, state, device, speed, _settings, _log.MarkSession(),
            DiagnosticMap(state), _library.Workshop.ActiveVersions(), BuildDailyChestsDiagnosticSummary(state, device))))
        {
            live?.Dispose();
            _feedbackMark = new(index, null, false);
        }
    }

    private async Task RunQuickCaptureWriterAsync()
    {
        await foreach (var item in _quickCaptures.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                await item.Snapshot.End.ConfigureAwait(false);
                ExportFeedback(item);
            }
            catch (Exception ex)
            {
                NoteFault(ex, "F11");
                _feedbackMark = new(item.Index, null, false);
            }
            finally { item.Frame?.Dispose(); }
        }
    }

    private void ExportFeedback(QuickCaptureItem item)
    {
        var stamp = item.CapturedAt.ToOffset(TimeSpan.FromHours(8)).ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);
        var file = Path.Combine(Directory.CreateDirectory(ExportFolder).FullName, $"F11-{_log.SessionId}-{stamp}-{item.Index}.zip");
        string? reason = item.Frame == null ? "diagnostics.noFrame" : null;
        bool complete;
        try
        {
            var atlas = ResolveDiagnosticAtlas(item.MapId);
            Diagnostics.IncidentSnapshot? shot = null;
            if (item.Frame is { } frame)
            {
                try
                {
                    shot = Diagnostics.EncodeIncident("user_mark", "f11", item.CapturedAt,
                        frame, item.State, atlas, item.FlightSpeed);
                }
                catch (Exception ex)
                {
                    reason = "diagnostics.imageFailed";
                    _log.Add(reason, ex.GetType().Name);
                }
                if (item.Settings.Developer && shot != null)
                {
                    try { WriteQuickCapture(item, frame, shot, _shotStop.Token); }
                    catch (Exception ex) { _log.Add("diagnostics.captureCopyFailed", ex.GetType().Name); }
                }
            }
            else _log.Add("diagnostics.noFrame");
            complete = _diagnostics.Export(file, 0, item.State, item.Settings, atlas, item.Device, VersionText, item.Packs,
                _text, item.Chests, item.CapturedAt, shot, item.Snapshot, reason);
        }
        catch (Exception ex)
        {
            _log.Add("diagnostics.logOnly", ex.GetType().Name);
            complete = _diagnostics.WritePackage(file, item.Snapshot, zip =>
            {
                using var writer = new StreamWriter(zip.CreateEntry("status.txt").Open());
                writer.WriteLine($"[diagnostics.logOnly] {_text("diagnostics.logOnly")} ({ex.GetType().Name})");
                if (reason != null) writer.WriteLine($"[{reason}] {_text(reason)}");
                writer.WriteLine($"F11 {item.CapturedAt:O} start={item.State.StartId} run={item.State.RunId}");
            });
            reason = "diagnostics.logOnly";
        }
        _feedbackMark = new(item.Index, file, complete, reason);
        LogRetention.TrimExports(ExportFolder, _log.SessionId, file);
    }

    private void WriteQuickCapture(QuickCaptureItem item, Frame frame, Diagnostics.IncidentSnapshot shot, CancellationToken cancel) =>
        WriteQuickCapture(item.Index, item.CapturedAt, item.State, frame, shot, "f11", cancel);

    private void WriteQuickCapture(int index, DateTimeOffset capturedAt, RunView state, Frame frame, Diagnostics.IncidentSnapshot shot, string prefix, CancellationToken cancel)
    {
        string dayFolder = Path.Combine(QuickCaptureRoot, capturedAt.ToString("yyyy-MM-dd"));
        string file = $"{prefix}_{capturedAt:HHmmss_fff}_n{index:D4}_{frame.Width}x{frame.Height}.png";
        WriteScreenshotAs(dayFolder, file, frame, cancel);

        var live = state.Live;

        var record = new
        {
            index,
            file,
            capturedAt = capturedAt.ToString("O"),
            frameSequence = frame.Sequence,
            width = frame.Width,
            height = frame.Height,
            plugin = state.Plugin,
            runState = state.State.ToString(),
            status = live.Status,
            goalIndex = live.GoalIndex,
            mapId = shot.MapId,
            page = live.Page,
            overlay = live.Overlay,
            poseWorldX = live.Pose?.X,
            poseWorldY = live.Pose?.Y,
            poseMapX = shot.PoseMapX,
            poseMapY = shot.PoseMapY,
            targetWorldX = live.Target?.X,
            targetWorldY = live.Target?.Y,
            targetMapX = shot.TargetMapX,
            targetMapY = shot.TargetMapY,
            headingDeg = live.HeadingDeg,
            cameraDeg = live.CameraDeg,
            mounted = live.Mounted,
            flying = live.Flying,
            confidence = live.Confidence
        };
        string line = JsonSerializer.Serialize(record) + Environment.NewLine;
        File.AppendAllText(Path.Combine(dayFolder, "manifest.jsonl"), line);

        string poseText = shot.PoseMapX.HasValue && shot.PoseMapY.HasValue ? $"({shot.PoseMapX:F1},{shot.PoseMapY:F1})" : "none";
        string camText = live.CameraDeg is { } cam ? $"{cam:F0}" : "null";
        _log.Add("dailyChests.capture", $"{file} mapXY={poseText} cam={camText} fly={live.Flying} status={live.Status}");
    }

    private bool SaveScreenshot()
    {
        if (Interlocked.Exchange(ref _savingShot, 1) != 0) return false;
        try
        {
            var cancel = _shotStop.Token;
            cancel.ThrowIfCancellationRequested();
            using var frame = _device.CaptureOnce(_settings.Device, cancel);
            string name = WriteScreenshot(ShotFolder, frame, cancel);
            _shot = new(_shot.Sequence + 1, name, null);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception error)
        {
            string key = error switch
            {
                DataError issue => issue.Key,
                UnauthorizedAccessException => "storage.access",
                _ => "shot.failed"
            };
            _shot = new(_shot.Sequence + 1, _shot.File, key);
            return false;
        }
        finally { Volatile.Write(ref _savingShot, 0); }
    }

    // Keep the original client origin, including any in-game letterboxing used for calibration.
    internal static string WriteScreenshot(string folder, Frame frame, CancellationToken cancel)
    {
        string name = $"APAP_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{frame.Width}x{frame.Height}.png";
        return WriteScreenshotAs(folder, name, frame, cancel);
    }

    private static string WriteScreenshotAs(string folder, string name, Frame frame, CancellationToken cancel)
    {
        var data = Diagnostics.EncodePixels(frame, lossless: true);
        cancel.ThrowIfCancellationRequested();
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, name);
        string temp = Path.Combine(folder, Path.GetRandomFileName());
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(data);
            File.Move(temp, path);
        }
        finally { File.Delete(temp); }
        return name;
    }

    private async Task<object> CopyScreenshot(CancellationToken cancel)
    {
        var file = _shot.File ?? throw new DataError("shot.gone");
        if (_child) return file; // The main desktop owns the clipboard.
        return await CopyScreenshot(_root, file, cancel).ConfigureAwait(false);
    }

    internal static async Task<bool> CopyScreenshot(string root, string file, CancellationToken cancel)
    {
        string path = Path.Combine(ScreenshotsAt(root), file);
        if (!File.Exists(path)) throw new DataError("shot.gone");
        using var stream = File.OpenRead(path);
        var bitmap = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        bitmap.Freeze();
        try
        {
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(
                () => System.Windows.Clipboard.SetImage(bitmap), System.Windows.Threading.DispatcherPriority.Normal, cancel);
            return true;
        }
        catch (System.Runtime.InteropServices.ExternalException) { throw new DataError("shot.clipboard"); }
    }
}
