using APAPNext.Games.AzurPromilia.Perception;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using APAPNext.Core.Screen;
using APAPNext.Core.Storage;
using APAPNext.Core.Vision;
using APAPNext.Games.AzurPromilia;
using APAPNext.Games.AzurPromilia.Combat;
using APAPNext.Games.AzurPromilia.Flight;
using APAPNext.Games.AzurPromilia.Navigation;
using APAPNext.Tasks;
using APAPNext.Windows;

namespace APAPNext.Desktop;

// Created and stopped on the dispatcher. The worker owns resources until Completion.
internal sealed partial class TaskSession(GameWindow game, FrameSlot slot, ForegroundInput input, PoseMonitor monitor,
    WorkspaceStore store, string mapId, long id)
{
    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(input.Token);
    private readonly Stopwatch clock = new();
    private readonly TaskVision vision = new();
    private volatile string phase = "校验中", message = "", step = "";
    private volatile string? taskId;
    private string? departure;
    // Published atomically by the patrol worker. The UI never polls SQLite for live markers.
    private Discovery[] recent = [];
    public void ApplyReview(long rowId, string review) =>
        System.Collections.Immutable.ImmutableInterlocked.Update(ref recent, rows =>
            rows.Select(row => row.Id == rowId ? row with { Review = review } : row).ToArray());
    private volatile bool running;
    private GameActions actions = null!;
    private bool automatic;
    private long lastFix;
    private sealed record Progress(int? Step, int? Steps, int? Queue, int? Routes);
    private volatile Progress progress = new(null, null, null, null);
    private Task completion = Task.CompletedTask;
    public bool Busy => !completion.IsCompleted;
    public object Snapshot()
    {
        var p = progress;
        return new { running, busy = Busy, taskId, runId = taskId == null ? (long?)null : id,
            phase, step, message, elapsedMs = clock.ElapsedMilliseconds,
            observations = Volatile.Read(ref recent).Select(hit => new
            {
                id = hit.Id, review = hit.Review, kind = hit.Kind,
                group = hit.Group is { } g ? new { site = g.Site, x = g.X, y = g.Y, members = g.Members } : null,
                estimate = hit.Estimate is { } e ? new { x = e.X, y = e.Y, site = e.Site, bearings = e.Bearings, errorMeters = e.ErrorMeters } : null, mapId = hit.MapId, x = hit.X, y = hit.Y,
                source = hit.Source, frameId = hit.FrameId, confirmed = hit.Confirmed
            }).ToArray(),
            stepIndex = p.Step, stepTotal = p.Steps, queueIndex = p.Queue, queueTotal = p.Routes };
    }

    public Task StartAsync(JsonElement request)
    {
        stop.CancelAfter(TimeSpan.FromSeconds(25));
        completion = Task.Run(() => RunAsync(request));
        return started.Task;
    }

    public async Task StopAsync()
    {
        if (Busy)
        {
            var cancel = stop.CancelAsync();
            input.ReleaseAll();
            await cancel;
        }
        await completion;
    }

    private async Task RunAsync(JsonElement request)
    {
        var token = stop.Token;
        try
        {
            if (request.GetProperty("type").GetString() is "detectMap" or "switchMap")
            {
                if (!input.Access.Allowed) throw new InvalidDataException(input.Access.Message);
                if (monitor.Map is not { } atlas || atlas.Id != mapId) throw new InvalidDataException("请等待底图加载");
                var currentFrame = slot.Latest ?? throw new InvalidDataException("请等待游戏画面");
                vision.Load(store.Root, currentFrame.Content, null, [], false);
                bool change = request.GetProperty("type").GetString() == "switchMap";
                clock.Start();
                running = true;
                phase = "等待游戏前台";
                started.SetResult();
                await WaitForGameAsync(token);
                stop.CancelAfter(TimeSpan.FromSeconds(35));
                input.BeginTask(token);
                try
                {
                    phase = change ? $"切换至{AdventureMap.Name(mapId)}" : "检测游戏地图";
                    var view = await new GameActions(input, 1).OpenRegion(atlas, change, vision, Fresh, token);
                    phase = "游戏地图 · " + view.Label;
                    message = change ? "地图已核对，未传送角色" : "检测结果 · " + view.Label;
                }
                finally { input.EndTask(); }
                return;
            }
            var plan = TaskPlan.Parse(request, mapId, store.Load,
                () => FlightSpeedRef.Load(Path.Combine(store.Root, "flight_speed_reference.json")));
            if (!input.Access.Allowed) throw new InvalidDataException(input.Access.Message);
            if (plan.Destination == null)
            {
                if (monitor.Map?.Id != mapId) throw new InvalidDataException("请先加载当前地图并标定");
                if (plan.TerrainBoost && monitor.Map.Patrol == null)
                    throw new InvalidDataException("地形补升需要本机巡航地形目录，请先导入或取消勾选");
                automatic = plan.AutoAnchor;
                if (!automatic && monitor.Latest == null) throw new InvalidDataException("请先标定并返回游戏主界面，等待定位");
                if (!monitor.CameraAvailable && (plan.Manifest != null || plan.Routes.Any(r => r.Steps.Any(s => s is Movement or ObserveSnapshot))))
                    throw new InvalidDataException("镜头校正需要 APAP_ARROW_ONNX 和原始鼠标观测");
                actions = new(input, Sensitivity.Load().Ppd);
            }
            var frame = slot.Latest ?? throw new InvalidDataException("等待采集画面后重试");
            vision.Load(store.Root, frame.Content, plan.Destination, plan.Routes, plan.Rotation != null);
            message = vision.Notice;
            using var db = store.Open();
            if (slot.Latest is not { } latest || Stopwatch.GetElapsedTime(latest.ReceivedAt).TotalMilliseconds > 500 ||
                latest.Content.Width != frame.Content.Width || latest.Content.Height != frame.Content.Height)
                throw new InvalidDataException("采集画面过期或尺寸变化，请重试");
            token.ThrowIfCancellationRequested();
            var row = db.AddRun(new(id, plan.Id, DateTimeOffset.Now, "running"));
            var result = "failed";
            try
            {
                stop.CancelAfter(Timeout.Infinite);
                token.ThrowIfCancellationRequested();
                taskId = plan.Id;
                clock.Start();
                phase = "等待游戏前台";
                running = true;
                started.SetResult();
                await WaitForGameAsync(token);
                input.BeginTask(token);
                if (automatic && plan.Route?.Steps[0] is not Teleport) await Prepare(token);
                var pulse = plan.ScanPulse ? new ScanPulse() : null;
                if (plan.Destination != null) await Menu(plan.Destination, token);
                else if (plan.Manifest != null) await Daily(plan.Manifest, db, token);
                else do
                {
                    for (int i = 0; i < plan.Routes.Length; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        progress = new(1, plan.Routes[i].Steps.Length, i + 1, plan.Routes.Length);
                        await Patrol(plan, plan.Routes[i], plan.Names[i], db, pulse, token);
                    }
                } while (plan.Id == "shiny");
                token.ThrowIfCancellationRequested();
                result = "completed";
            }
            catch (Exception) when (token.IsCancellationRequested || input.StopReason != null)
            {
                result = "stopped";
                message = input.StopReason ?? "已停止";
                LogFailure(phase, message);
                started.TrySetException(new InvalidDataException("启动已取消"));
            }
            finally
            {
                input.EndTask();
                if (!db.FinishRun(row, result, DateTimeOffset.Now)) throw new InvalidDataException("运行记录更新失败");
                if (result != "failed") phase = result == "completed" ? "已完成" : "已停止";
            }
        }
        catch (Exception ex)
        {
            var failedPhase = phase;
            phase = stop.IsCancellationRequested ? "已停止" : "失败";
            message = stop.IsCancellationRequested ? "启动已取消" : ex switch
            {
                FixTimeout => $"{ex.Message} · {monitor.TrackingStatus}",
                InvalidDataException or InvalidOperationException => ex.Message,
                FileNotFoundException => "缺少资源：" + Path.GetFileName(((FileNotFoundException)ex).FileName),
                _ => $"任务配置或执行异常：{ex.GetType().Name}"
            };
            LogFailure(failedPhase, message, ex);
            started.TrySetException(new InvalidDataException(message, ex));
        }
        finally
        {
            clock.Stop();
            running = false;
            vision.Dispose();
        }
    }

    private async Task WaitForGameAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        bool requested = game.RequestForegroundFromHost();
        const int timeoutSeconds = 15;
        int shown = 0;
        while (!game.Foreground)
        {
            token.ThrowIfCancellationRequested();
            if (!game.Alive) throw new InvalidDataException("游戏窗口已变化，请停止采集后重新采集");
            int remaining = timeoutSeconds - (int)(clock.ElapsedMilliseconds / 1000);
            if (remaining <= 0)
            {
                string hint = game.Minimized ? "请还原游戏窗口" : "启动后请用 Alt+Tab 切回游戏";
                throw new InvalidDataException($"等待游戏前台超时，{hint}，然后保持游戏在前台。尚未发送游戏输入。");
            }
            if (shown != remaining)
            {
                shown = remaining;
                phase = game.Minimized ? $"请还原游戏窗口 · {remaining} 秒" :
                    requested && remaining == timeoutSeconds ? "正在切换到游戏" : $"请用 Alt+Tab 切回游戏 · {remaining} 秒";
            }
            await Task.Delay(40, token);
        }
        token.ThrowIfCancellationRequested();
    }

    private void LogFailure(string failedPhase, string reason, Exception? ex = null)
    {
        try
        {
            var logDir = Path.GetDirectoryName(store.Root) ?? store.Root;
            Directory.CreateDirectory(logDir);
            File.AppendAllText(Path.Combine(logDir, "task.log"),
                $"[{DateTimeOffset.Now:O}] run={id} task={taskId} map={mapId} phase={failedPhase} step={step} tp={departure} msg={reason} ex={ex?.GetType().Name}{Environment.NewLine}");
        }
        catch { }
    }

    public void Dispose() => stop.Dispose();

    private async Task<FrameSnapshot> Fresh(CancellationToken token)
    {
        long after = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(after).TotalSeconds < 3)
        {
            await Task.Delay(20, token);
            if (slot.Latest is { } f && f.ReceivedAt > after && Stopwatch.GetElapsedTime(f.ReceivedAt).TotalMilliseconds < 250) return f;
        }
        throw new InvalidDataException("等待新画面超时");
    }

    private async Task WaitForMapOpen(CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            await Task.Delay(200, token);
            var view = vision.ReadMap(await Fresh(token), token);
            if (view.CanAnchor(mapId)) return;
            if (view.Layer != MapLayer.Unknown)
                throw new InvalidDataException($"无法标定：请确认{AdventureMap.Name(mapId)}已打开且标记面板已关闭");
        } while (timer.ElapsedMilliseconds < 4500);
        throw new InvalidDataException("按 M 后未确认冒险地图，已停止重复开关");
    }

    private async Task WaitForWorld(CancellationToken token, bool landing = false)
    {
        var guard = new PatrolFixRecovery();
        var timer = Stopwatch.StartNew();
        string reason;
        do
        {
            var frame = await Fresh(token);
            bool ready = vision.WorldReady(frame, token);
            bool fresh = Stopwatch.GetElapsedTime(frame.ReceivedAt).TotalMilliseconds <= 750;
            if (landing ? guard.LandingReady((long)(frame.ReceivedAt * (1000d / Stopwatch.Frequency)),
                    timer.ElapsedMilliseconds, fresh && ready)
                : guard.ConfirmHud(fresh, !ready, ready)) return;
            reason = !fresh ? "画面过期" : !ready ? "未确认可操作的主界面控件" : "姿态未稳定";
            await Task.Delay(60, token);
        } while (timer.ElapsedMilliseconds < (landing ? 45000 : 4000));
        throw new InvalidDataException($"未确认可操作的主界面（{reason}）");
    }

    private async Task Prepare(CancellationToken token, bool force = false, FlyWaypoint? water = null)
    {
        phase = "检查大地图定位";
        await Task.Delay(250, token);
        if (force || monitor.Latest is not { } initial || Stopwatch.GetElapsedTime(initial.Frame.ReceivedAt).TotalMilliseconds > 250)
        {
            var view = vision.ReadMap(await Fresh(token), token);
            if (view.Layer == MapLayer.Unknown)
            {
                phase = "确认主界面后开图";
                await WaitForWorld(token);
                await input.KeyTapAsync('M', token);
                await WaitForMapOpen(token);
            }
            else if (!view.CanAnchor(mapId))
                throw new InvalidDataException($"无法标定：请切到{AdventureMap.Name(mapId)}并关闭标记面板");
            phase = "大地图自动标定";
            await Task.Delay(350, token);
            string? error = null;
            for (int i = 0; i < 4; i++)
            {
                token.ThrowIfCancellationRequested();
                error = await monitor.Anchor().WaitAsync(TimeSpan.FromSeconds(12), token);
                if (error == null) break;
                await Task.Delay(250, token);
            }
            if (error != null) throw new InvalidDataException(error);
            if (water != null)
            {
                mapArrival = null;
                if (monitor.Absolute is { } first && first.Covers(water))
                {
                    await Task.Delay(150, token);
                    if (await monitor.Anchor().WaitAsync(TimeSpan.FromSeconds(12), token) == null &&
                        monitor.Absolute is { } second && first.Confirms(second, water))
                        mapArrival = (first, second);
                }
            }
            await input.KeyTapAsync('M', token);
            phase = "关图后确认主界面";
            await WaitForWorld(token);
            lastFix = Stopwatch.GetTimestamp();
        }
        if (water == null) await Fix(token, timeoutMs: force ? 5000 : 20000);
    }

    private async Task<PoseMonitor.Reading> Calibrate(PoseMonitor.Reading pose, CancellationToken token, Movement? movement = null)
    {
        phase = "短距直行校正镜头";
        var timer = Stopwatch.StartNew();
        monitor.Calibrating = true;
        try
        {
            while (pose.Camera == null && timer.ElapsedMilliseconds < 1500)
            {
                if (PatrolFixRecovery.WithinGoal(movement, pose.X, pose.Y)) return pose;
                var hits = vision.Read(pose.Frame, token, out _, hud: true);
                if (hits.Overlaps(["combat", "overlay"]) || vision.Locked(pose.Frame) || Expired(pose.Frame) ||
                    !hits.Overlaps(["ground", "mounted", "airborne"])) return pose;
                if (movement != null && !PatrolFixRecovery.CanCalibrate(movement, hits.Contains("airborne"))) return pose;
                input.Sustain('W');
                pose = await Fix(token, timeoutMs: 350, duringCalibration: true);
            }
        }
        finally { input.ReleaseAll(); monitor.Calibrating = false; }
        if (pose.Camera == null && movement is FlyWaypoint)
        {
            if (PatrolFixRecovery.WithinGoal(movement, pose.X, pose.Y)) return pose;
            throw new FixTimeout(unstableCourse: true);
        }
        if (pose.Camera == null) throw new InvalidDataException("直行位移或箭头未稳定，镜头校正失败");
        return pose;
    }

    private async Task<PoseMonitor.Reading> Fix(CancellationToken token, bool camera = false, int timeoutMs = 20000, string waitingPhase = "等待定位",
        bool duringCalibration = false, bool stableFlight = false, Func<bool>? bridge = null)
    {
        long after = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(after).TotalMilliseconds < timeoutMs)
        {
            token.ThrowIfCancellationRequested();
            var p = monitor.Latest;
            if (p == null || stableFlight && !p.Stable || p.Frame.ReceivedAt <= lastFix || Stopwatch.GetElapsedTime(p.Frame.ReceivedAt).TotalMilliseconds > 200)
            {
                if (p == null && bridge?.Invoke() == true)
                {
                    await Task.Delay(10, token);
                    continue;
                }
                if (input.HeldCount > 0 && (p == null || Stopwatch.GetElapsedTime(after).TotalMilliseconds > 150)) input.ReleaseAll();
                if (Stopwatch.GetElapsedTime(after).TotalSeconds > 1) phase = waitingPhase;
                await Task.Delay(5, token);
                continue;
            }
            lastFix = p.Frame.ReceivedAt;
            if (!camera || p.Camera != null) return p;
            input.ReleaseAll();
            if (automatic)
            {
                p = await Calibrate(p, token);
                if (p.Camera != null) return p;
            }
            else phase = "请在安全路段按 W 直行校正镜头";
        }
        throw new FixTimeout(duringCalibration);
    }

    private void Click(ScreenArea a) => input.ClickNormalized(a.X + a.Width / 2, a.Y + a.Height / 2);

    private async Task Menu(string target, CancellationToken token)
    {
        phase = "识别页面";
        var menu = new MenuNavigationTask(vision.Screens, vision.Graph!, target);
        var timer = Stopwatch.StartNew();
        var outcome = await menu.RunAsync(id, async ct =>
        {
            if (timer.Elapsed.TotalSeconds > 45) throw new InvalidDataException("页面导航超时");
            await Task.Delay(180, ct);
            var hits = vision.Read(await Fresh(ct), ct, out _);
            var state = vision.Screens.Recognize(hits);
            step = $"{state.Overlay ?? state.BasePage ?? "识别中"} → {target}";
            return new(hits, hits.Contains("overlay"));
        }, async (_, action, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            if (action.Dismiss?.Area is { } area) Click(area);
            else if (action.Edge is { Action: PageAction.Click } e) Click(vision.Screens.Pages[e.From].Interactions![e.Target!]);
            else await input.KeyTapAsync(action.Edge?.Target is { Length: 1 } key && action.Edge.Action == PageAction.Shortcut
                ? key[0] : (ushort)27, ct);
            await Task.Delay(500, ct);
        }, input.ReleaseAll, token);
        if (outcome != MenuNavigationTask.Outcome.Arrived) throw new InvalidDataException("页面受阻或无可用路径");
    }

    private async Task Face(double target, CancellationToken token)
    {
        for (int i = 0; i < 14; i++)
        {
            var pose = await Fix(token, true);
            phase = "调整朝向";
            var delta = CameraCourse.Delta(target, pose.Camera!.Value);
            if (Math.Abs(delta) < 4) return;
            actions.Turn(delta);
            await Task.Delay(160, token);
        }
        throw new InvalidDataException("镜头未对准");
    }

    private async Task<ReadOnlyMemory<byte>> Capture(CancellationToken token)
    {
        phase = "截图";
        var f = await Fresh(token);
        return TaskVision.Jpeg(f, game.ClientArea);
    }

    private async Task Daily(DailyChestManifest manifest, AppDb db, CancellationToken token)
    {
        int count = 0, errors = 0;
        await DailyChestSnapshotTask.RunAsync(id, manifest, DateOnly.FromDateTime(DateTime.Now), store.Root, db,
            async (point, ct) =>
            {
                step = $"{++count}/{manifest.Points.Count} · {point.PointId}";
                progress = new(count, manifest.Points.Count, null, null);
                var goal = point.Approach!;
                var arrival = new ArrivalEvidence();
                var timer = Stopwatch.StartNew();
                while (timer.Elapsed.TotalSeconds < 60)
                {
                    var pose = await Fix(ct, true);
                    phase = "前往观测点";
                    var hits = vision.Read(pose.Frame, ct, out _, hud: true);
                    if (Expired(pose.Frame) || !hits.Contains("ground") || hits.Overlaps(["airborne", "combat", "overlay"]))
                    {
                        input.ReleaseAll();
                        arrival.Interrupt();
                        continue;
                    }
                    var dx = goal.X - pose.X;
                    var dy = goal.Y - pose.Y;
                    var state = arrival.Observe(Milliseconds(pose.Frame), new(pose.X, pose.Y), double.Hypot(dx, dy), goal.ArrivalRadius);
                    if (state == ApproachState.Moving) actions.Move(CameraCourse.Delta(Math.Atan2(dx, dy) * 180 / Math.PI, pose.Camera!.Value));
                    else input.ReleaseAll();
                    if (state == ApproachState.Arrived) return new(pose.X, pose.Y);
                }
                throw new InvalidDataException("观测点未到达");
            }, Face, actions.Pitch, Capture, failure =>
            {
                errors++;
                message = $"{failure.PointId}：" + (failure.Error is InvalidDataException ? failure.Error.Message :
                    failure.Error is IOException ? "截图已存在或写入失败" : "观测点执行失败");
            }, input.ReleaseAll, token);
        if (errors == count) throw new InvalidDataException(message);
    }

    private static long Milliseconds(FrameSnapshot f) => (long)(f.ReceivedAt * (1000d / Stopwatch.Frequency));
    private static bool Expired(FrameSnapshot f) => Stopwatch.GetElapsedTime(f.ReceivedAt).TotalMilliseconds > 200;

    private async Task Patrol(TaskPlan plan, RouteSchema route, string routeName, AppDb db, ScanPulse? pulse, CancellationToken token)
    {
        departure = (route.Steps[0] as Teleport)?.TpId;
        var patrol = new PatrolTask(route, plan.Speed!, plan.Rotation, terrain: monitor.Map?.Patrol);
        var atlas = monitor.Map!;
        await using var records = new DiscoveryWriter(db, (count, reason) =>
            message = $"有 {count} 条发现记录未保存（{reason}）", hit =>
        {
            System.Collections.Immutable.ImmutableInterlocked.Update(ref recent, rows => EggGroups.Attach(rows.Any(r => r.Id == hit.Id)
                ? rows.Select(r => r.Id == hit.Id ? r with { Estimate = hit.Estimate } : r).ToArray()
                : rows.Prepend(hit).Take(128).ToArray(), atlas.EggSites, atlas.UnitsPerMeter));
            if (hit.Estimate != null)
            {
                if (hit.Review == "active") message = $"{(hit.Kind == "egg" ? "蛋" : "特殊奇波")} · 估算目标 {hit.Estimate.X:F1}, {hit.Estimate.Y:F1}";
                return;
            }
            if (hit.Source == "world_observer")
            {
                message = $"观测到{(hit.Kind == "egg" ? "蛋" : "特殊奇波")}浮标 · 可在地图查看截图";
                return;
            }
            var label = hit.Source == "minimap_estimate" ? "估算目标" : "观测位置";
            message = $"发现 {hit.Kind} · {label} {hit.X:F1}, {hit.Y:F1}";
        });
        long Add(Discovery hit) => records.Add(hit.Evidence is { } info
            ? hit with { Evidence = info with { Route = routeName } } : hit);
        var execution = new PatrolExecution(patrol, input, actions, vision, plan.MountKey, automatic,
            text => phase = text, text => message = text, monitor.Map, plan.TerrainBoost, plan.Escape, Add, pulse);
        var recovery = new PatrolFixRecovery();
        var stalled = Stopwatch.StartNew();
        int previous = -1;
        bool calibrationFailed = false;
        PoseMonitor.Reading? trusted = null;
        async Task<PatrolTask.Observation> Read(CancellationToken ct)
        {
            var current = route.Steps.ElementAtOrDefault(patrol.Index);
            if (previous != patrol.Index) { previous = patrol.Index; trusted = null; calibrationFailed = false; stalled.Restart(); }
            if (stalled.Elapsed.TotalSeconds > 90) throw new InvalidDataException("航点未确认，已超时");
            step = $"{Math.Min(patrol.Index + 1, route.Steps.Length)}/{route.Steps.Length} · {current?.GetType().Name}";
            progress = progress with { Step = Math.Min(patrol.Index + 1, route.Steps.Length) };
            bool fighting = execution.Fighting;
            bool navigate = automatic && !fighting && !patrol.InCombat && current is Movement;
            async Task<PoseMonitor.Reading> ReadPose(CancellationToken token)
            {
                long checkedAt = 0;
                bool Bridge()
                {
                    if (execution.Boosting || !navigate || current is not FlyWaypoint goal || trusted is not { Native: true, Camera: double yaw } last ||
                        route.Steps.ElementAtOrDefault(patrol.Index + 1) is not FlyWaypoint next ||
                        !input.IsHeld('W') || !game.Foreground ||
                        monitor.Missing is not { Vector: { Strength: >= .8 } vector } gap || Expired(gap.Frame) ||
                        gap.Frame.ReceivedAt <= last.Frame.ReceivedAt ||
                        !FlightCorridor.CanBridge(new(last.X, last.Y), goal, next, atlas.UnitsPerMeter,
                            Milliseconds(gap.Frame), Stopwatch.GetElapsedTime(last.Frame.ReceivedAt).TotalSeconds,
                            yaw, vector.Bearing, gap.Velocity)) return false;
                    if (gap.Frame.ReceivedAt == checkedAt) return true;
                    if (!FlightClear(gap.Frame, token) || !input.IsHeld('W') ||
                        Stopwatch.GetElapsedTime(last.Frame.ReceivedAt).TotalSeconds > .6) return false;
                    token.ThrowIfCancellationRequested();
                    phase = "直线短时失锁 · 地形位移复核";
                    input.Sustain('W');
                    checkedAt = gap.Frame.ReceivedAt;
                    return true;
                }
                var reading = await Fix(token, timeoutMs: fighting ? 600 : navigate ? 3000 : 20000,
                    stableFlight: navigate && current is FlyWaypoint, bridge: Bridge,
                    waitingPhase: current is Teleport tp ? $"等待落地 · {tp.TpId}" : "等待定位");
                if (!navigate || reading.Camera != null) return reading;
                execution.Release();
                try { return await Calibrate(reading, token, current as Movement); }
                catch (FixTimeout) when (current is FlyWaypoint)
                {
                    calibrationFailed = true;
                    throw;
                }
            }
            PatrolTask.Observation? arrival = null;
            async Task<PatrolTask.Observation> Observe(CancellationToken c)
            {
                if (arrival != null) return arrival;
                var pose = await ReadPose(c);
                trusted = pose.Stable ? pose : null;
                return execution.Observe(pose.Frame, new(pose.X, pose.Y), pose.Camera,
                    pose.UnitsPerPixel, current, mapId, id, c, pose.Score, pose.Native, pose.SigmaMeters, pose.Velocity);
            }
            var observed = navigate
                ? await recovery.ReadAsync(patrol.Index, Observe, execution.Release,
                    async c =>
                    {
                        trusted = null;
                        patrol.ResetPositionEvidence();
                        if (current is FlyWaypoint goal && monitor.CameraAvailable)
                            arrival = await RecoverFlight(goal, plan.Speed!.ObservedCruise, stalled, calibrationFailed, c);
                        else await Prepare(c, force: true);
                    }, text => phase = text, ct)
                : await Observe(ct);
            if (execution.Fighting)
            {
                if (!fighting) monitor.ResetCourse();
                stalled.Restart();
            }
            return observed;
        }
        async Task Dispatch(long run, PatrolTask.Command cmd, CancellationToken ct)
        {
            if (cmd.Kind == PatrolTask.ActionKind.Execute && cmd.Step is Teleport tp)
            {
                execution.Release();
                phase = $"核对{AdventureMap.Name(mapId)}并选择传送点 · {tp.TpId}";
                await actions.TeleportTo(tp, monitor.Map!, vision, Fresh, ct);
                phase = $"等待落地 · {tp.TpId}";
                await WaitForWorld(ct, landing: true);
                monitor.Seek(tp.LandingPos.X, tp.LandingPos.Y);
                lastFix = Stopwatch.GetTimestamp();
            }
            else if (cmd.Kind == PatrolTask.ActionKind.Execute && cmd.Step is ObserveSnapshot shot)
            {
                await Face(shot.TargetYawDeg, ct);
                await actions.Pitch(shot.PitchResetPreset, ct);
                await Task.Delay(shot.SettleMs, ct);
                var image = await Capture(ct);
                var folder = Directory.CreateDirectory(Path.Combine(store.Root, "captures", "patrol"));
                await File.WriteAllBytesAsync(Path.Combine(folder.FullName, $"{run}-{Guid.NewGuid():N}.jpg"), image, ct);
                execution.CapturedPoint = shot.PointId;
            }
            else await execution.DispatchAsync(cmd, c => Prepare(c, force: true),
                async c => (await Fix(c, timeoutMs: 500)).Frame, ct);
        }
        try { await patrol.RunAsync(id, Read, Dispatch, Add, execution.Release, token, actions.Attack); }
        finally { await execution.DrainScans(); }
    }
}
