using System.Diagnostics;
using System.IO;
using System.Text.Json;
using APAPNext.Core.Engine;
using APAPNext.Core.Vision;
using APAPNext.Games.AzurPromilia;
using APAPNext.Windows;
using APAPNext.Windows.Capture;

namespace APAPNext.Desktop;

internal sealed class CaptureController
{
    public TaskRunner Runner { get; } = new();
    public PoseMonitor? Monitor { get; private set; }
    private WorldMap? selected;
    private CancellationTokenSource? trackingStop;
    private Task tracking = Task.CompletedTask;
    public string MapId { get; private set; } = Environment.GetEnvironmentVariable("APAP_MAP_ID") == "sprout_valley"
        ? "sprout_valley" : "felis";
    public bool HasAtlas => selected != null || Monitor?.Map != null;
    public byte[]? Atlas => selected?.PreviewJpeg ?? Monitor?.Atlas;

    public void SetMap(WorldMap map)
    {
        selected = map;
        MapId = map.Id;
        if (Monitor != null) StartTracking();
    }

    private void StartTracking()
    {
        var previousStop = trackingStop;
        previousStop?.Cancel();
        var previousTask = tracking;
        var stop = trackingStop = new();
        var monitor = Monitor = new PoseMonitor(game!, MouseAvailable, selected);
        tracking = Task.Run(async () =>
        {
            try { await previousTask; }
            finally { previousStop?.Dispose(); }
            if (!stop.IsCancellationRequested) await monitor.RunAsync(slot, stop.Token);
        });
    }
    public bool MouseAvailable { get; set; }
    public void OnMouse(nint packet)
    {
        if (Monitor is { } monitor && game?.Foreground == true) monitor.OnMouse(RelativeMouse.Read(packet));
    }
    private readonly Queue<object> history = new();
    private readonly FrameSlot slot = new();
    private readonly Stopwatch clock = new();
    private GameWindow? game;
    private WgcCapture? capture;
    private ForegroundInput? guard;
    private TaskSession? session;
    private long nextId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public bool Disabled { get; set; } = Environment.GetCommandLineArgs().Contains("--smoke");
    public bool Busy => session?.Busy == true;

    public Task StartTaskAsync(WorkspaceStore store, JsonElement request)
    {
        if (Busy) throw new InvalidDataException("已有任务正在执行或退出");
        if (Disabled || Runner.ActiveRunId == null || guard == null || guard.StopReason != null || Monitor == null)
            throw new InvalidDataException("请先启动采集");
        session?.Dispose();
        session = new(game!, slot, guard, Monitor, store, MapId, ++nextId);
        return session.StartAsync(request);
    }

    public void ApplyReview(long id, string review) => session?.ApplyReview(id, review);

    public Task StopTaskAsync() => session?.StopAsync() ?? Task.CompletedTask;
    private Task? running;
    private long previous;
    private double fps;
    private string state = "待启动";
    private string export = "";

    public void Start()
    {
        if (Disabled || running is { IsCompleted: false }) return;
        running = RunAsync();
    }

    private async Task RunAsync()
    {
        try
        {
            game = GameWindow.Find("AzurPromilia");
            if (game == null) { state = "未找到 AzurPromilia，请启动游戏后重试"; return; }
            previous = 0;
            fps = 0;
            clock.Restart();
            state = "正在采集";
            capture = new WgcCapture(game, slot);
            guard = new ForegroundInput(game, slot);
            StartTracking();
            try { await Runner.RunAsync((_, token) => capture.RunAsync(token), guard.Token); }
            finally
            {
                await StopTaskAsync();
                session?.Dispose();
                Monitor = null;
                trackingStop!.Cancel();
                await tracking;
                trackingStop.Dispose();
                trackingStop = null;
            }
        }
        catch (OperationCanceledException) when (guard?.StopReason != null) { }
        catch (Exception ex) { state = $"采集失败：{ex.Message}"; }
        finally
        {
            if (guard != null)
            {
                if (guard.StopReason != null) state = guard.StopReason;
                guard.Dispose();
                guard = null;
            }
            slot.Clear();
            Monitor = null;
            capture = null;
            fps = 0;
        }
    }

    public Task StopAsync(string reason)
    {
        guard?.Stop(reason);
        return running ?? Task.CompletedTask;
    }

    public object Snapshot()
    {
        var frame = slot.Latest;
        if (capture != null && clock.ElapsedMilliseconds >= 1000)
        {
            var count = capture.Count;
            fps = Math.Round((count - previous) / clock.Elapsed.TotalSeconds, 1);
            previous = count;
            clock.Restart();
        }
        var status = new
        {
            version = 1, type = "host.status", at = DateTimeOffset.Now,
            state, permission = guard?.Access.Message ?? "启动采集时检查输入权限",
            runId = Runner.ActiveRunId, pid = game?.Alive == true ? game.Pid : 0,
            foreground = game?.Foreground == true, minimized = game?.Minimized == true,
            fps, frames = capture?.Count ?? 0, held = guard?.HeldCount ?? 0,
            age = frame == null ? -1 : (int)Stopwatch.GetElapsedTime(frame.ReceivedAt).TotalMilliseconds,
            area = frame == null ? "—" : $"{frame.Content.Width} × {frame.Content.Height} (+{frame.Content.Left}, +{frame.Content.Top})",
            mapId = MapId, atlasReady = HasAtlas, panic = state == "急停" || guard?.StopReason == "急停",
            pose = Monitor?.Snapshot(), task = session?.Snapshot(), export
        };
        if (history.Count == 60) history.Dequeue();
        history.Enqueue(status);
        return status;
    }

    public async Task ExportAsync()
    {
        var records = history.ToArray();
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "APAP-Next", "data");
        try
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"diagnostic-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json");
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(records));
            export = "已导出到 %LOCALAPPDATA%\\APAP-Next\\data";
        }
        catch (Exception ex) { export = ex.Message; }
    }
}
