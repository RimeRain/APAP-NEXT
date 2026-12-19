using System.Text.Json;
using System.Threading.Channels;
using Apap.Games.AzurPromilia;
using OpenCvSharp;
using System.Windows.Media.Imaging;

namespace Apap.Desktop;

internal sealed partial class Workbench
{
    private sealed record ShotResult(int Sequence, string? File, string? Error);
    private sealed record QuickCaptureItem(
        int Index,
        DateTimeOffset CapturedAt,
        Frame Frame,
        RunView State,
        AtlasInfo Atlas);

    private volatile ShotResult _shot = new(0, null, null);
    private int _savingShot;
    private int _quickCaptureIndex;
    private readonly CancellationTokenSource _shotStop = new();
    private readonly Channel<QuickCaptureItem> _quickCaptures = Channel.CreateBounded<QuickCaptureItem>(
        new BoundedChannelOptions(24) { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait });
    private Task _quickCaptureWriter = Task.CompletedTask;
    private string ShotFolder => Path.Combine(_root, "screenshots");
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
        _quickCaptureWriter = Task.Run(() => RunQuickCaptureWriterAsync(_shotStop.Token));
    }

    private void StopQuickCaptureWriter()
    {
        _quickCaptures.Writer.TryComplete();
        while (_quickCaptures.Reader.TryRead(out var leftover))
            leftover.Frame.Dispose();
    }

    private void ScreenshotShortcut()
    {
        // The input thread only queues work. Encoding and disk I/O never delay key releases.
        ThreadPool.QueueUserWorkItem(_ => SaveScreenshot());
    }

    private void QuickCaptureShortcut()
    {
        // Non-blocking F11 collector: grab retained live frame + run pose immediately so rapid presses never stall input.
        if (_shotStop.IsCancellationRequested) return;
        int index = Interlocked.Increment(ref _quickCaptureIndex);
        var now = DateTimeOffset.Now;
        var state = _engine.View();
        var atlas = _library.Atlas;
        var live = _device.Acquire();
        if (live != null)
        {
            if (!_quickCaptures.Writer.TryWrite(new(index, now, live, state, atlas)))
                live.Dispose();
            return;
        }
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                var cancel = _shotStop.Token;
                var frame = _device.CaptureOnce(_settings.Device, cancel);
                if (!_quickCaptures.Writer.TryWrite(new(index, now, frame, _engine.View(), _library.Atlas)))
                    frame.Dispose();
            }
            catch (Exception) { }
        });
    }

    private async Task RunQuickCaptureWriterAsync(CancellationToken cancel)
    {
        try
        {
            await foreach (var item in _quickCaptures.Reader.ReadAllAsync(cancel).ConfigureAwait(false))
            {
                try
                {
                    WriteQuickCapture(item, cancel);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    _log.Add("dailyChests.captureFailed", ex.GetType().Name);
                }
                finally
                {
                    item.Frame.Dispose();
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            while (_quickCaptures.Reader.TryRead(out var leftover))
                leftover.Frame.Dispose();
        }
    }

    private void WriteQuickCapture(QuickCaptureItem item, CancellationToken cancel)
    {
        string dayFolder = Path.Combine(QuickCaptureRoot, item.CapturedAt.ToString("yyyy-MM-dd"));
        string file = $"f11_{item.CapturedAt:HHmmss_fff}_n{item.Index:D4}_{item.Frame.Width}x{item.Frame.Height}.png";
        WriteScreenshotAs(dayFolder, file, item.Frame, cancel);

        var live = item.State.Live;
        var atlas = item.Atlas;
        double? poseMapX = live.Pose is { } p && atlas.MetersPerPixel > 0 ? Math.Round(p.X / atlas.MetersPerPixel - atlas.Width / 2.0, 2) : null;
        double? poseMapY = live.Pose is { } p2 && atlas.MetersPerPixel > 0 ? Math.Round(atlas.Height / 2.0 - p2.Y / atlas.MetersPerPixel, 2) : null;
        double? targetMapX = live.Target is { } t && atlas.MetersPerPixel > 0 ? Math.Round(t.X / atlas.MetersPerPixel - atlas.Width / 2.0, 2) : null;
        double? targetMapY = live.Target is { } t2 && atlas.MetersPerPixel > 0 ? Math.Round(atlas.Height / 2.0 - t2.Y / atlas.MetersPerPixel, 2) : null;

        var record = new
        {
            index = item.Index,
            file,
            capturedAt = item.CapturedAt.ToString("O"),
            frameSequence = item.Frame.Sequence,
            width = item.Frame.Width,
            height = item.Frame.Height,
            plugin = item.State.Plugin,
            runState = item.State.State.ToString(),
            status = live.Status,
            goalIndex = live.GoalIndex,
            mapId = atlas.Id,
            page = live.Page,
            overlay = live.Overlay,
            poseWorldX = live.Pose?.X,
            poseWorldY = live.Pose?.Y,
            poseMapX,
            poseMapY,
            targetWorldX = live.Target?.X,
            targetWorldY = live.Target?.Y,
            targetMapX,
            targetMapY,
            headingDeg = live.HeadingDeg,
            cameraDeg = live.CameraDeg,
            mounted = live.Mounted,
            flying = live.Flying,
            confidence = live.Confidence
        };
        string line = JsonSerializer.Serialize(record) + Environment.NewLine;
        File.AppendAllText(Path.Combine(dayFolder, "manifest.jsonl"), line);

        string poseText = poseMapX.HasValue && poseMapY.HasValue ? $"({poseMapX:F1},{poseMapY:F1})" : "none";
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
        using var raw = Mat.FromPixelData(frame.Height, frame.Width, MatType.CV_8UC4, frame.Pixels, frame.Stride);
        using var image = new Mat();
        Cv2.CvtColor(raw, image, ColorConversionCodes.BGRA2BGR);
        var data = image.ToBytes(".png", [new ImageEncodingParam(ImwriteFlags.PngCompression, 1)]);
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

    private async Task<bool> CopyScreenshot(CancellationToken cancel)
    {
        var file = _shot.File;
        if (file == null || !File.Exists(Path.Combine(ShotFolder, file))) throw new DataError("shot.gone");
        using var stream = File.OpenRead(Path.Combine(ShotFolder, file));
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
