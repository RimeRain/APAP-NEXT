using System.Diagnostics;
using APAPNext.Core.Engine;
using APAPNext.Core.Storage;
using APAPNext.Core.Vision;
using APAPNext.Games.AzurPromilia;
using APAPNext.Games.AzurPromilia.Combat;
using APAPNext.Games.AzurPromilia.Flight;
using APAPNext.Games.AzurPromilia.Navigation;
using APAPNext.Games.AzurPromilia.Perception;

namespace APAPNext.Tasks;

// Per-route execution state. The host provides fresh captures and owns the map session.
public sealed class PatrolExecution(PatrolTask patrol, IInputBackend input, GameActions actions, TaskVision vision,
    ushort? mountKey, bool automatic, Action<string> phase, Action<string> message, WorldMap? map = null, bool terrainBoost = false, bool escape = false, Func<Discovery, long>? save = null, ScanPulse? pulse = null)
{
    private readonly DiscoveryTracker tracker = new(map?.UnitsPerMeter ?? 0, map?.EggSites, map?.Patrol);
    private readonly FlightProfile profile = new(map?.Patrol, patrol.ReferenceSpeed);
    private readonly TerrainGuard guard = new();
    private readonly ScanWorker scans = new();
    public Task DrainScans() => scans.DrainAsync();
    private long boostSince, stalledAt = -1, lastStallSample = -1;
    private bool wantBoost, stuck;
    public bool Boosting => boostSince != 0;
    private long heldSince, pulseFrame;
    private int attempts;
    private int lastRejoin = -1;
    private int rejoinCount;
    private int hoverSpeedAttempt = -1;
    private int lastPanel;
    public bool Fighting { get; private set; }
    public string? CapturedPoint { get; set; }

    private static ushort VerticalKey(VerticalHold hold) =>
        hold.Direction == VerticalDirection.Up ? (ushort)32 : (ushort)17;

    public void Release()
    {
        input.ReleaseAll();
        profile.Release();
        guard.Interrupt();
        boostSince = heldSince = pulseFrame = 0;
        wantBoost = false;
        stalledAt = -1;
    }

    public PatrolTask.Observation Observe(FrameSnapshot f, RoutePoint pose, double? camera, double unitsPerPixel,
        RouteStep? current, string mapId, long id, CancellationToken ct, double score = 0, bool native = false, double sigma = 0, TerrainMotion.Velocity? velocity = null)
    {
        long ms = (long)(f.ReceivedAt * (1000d / Stopwatch.Frequency));
        bool readSpeed = current is VerticalHold && patrol.RemainingDurationMs == 0 && !Fighting && !patrol.InCombat &&
            hoverSpeedAttempt != patrol.Index;
        var hits = vision.Read(f, ct, out var cruise, hud: true, vertical: current as VerticalHold, needSpeed: readSpeed,
            departure: current is Teleport or Takeoff || current is VerticalHold && patrol.AfterTakeoff);
        // A slow first OCR pass must not prevent the next fresh airborne frame from using the reference.
        if (readSpeed && hits.Contains("flightControls"))
        {
            lastPanel = cruise ?? patrol.ReferenceSpeed;
            hoverSpeedAttempt = patrol.Index;
        }
        if (current is VerticalHold && hoverSpeedAttempt == patrol.Index && hits.Contains("flightControls"))
            cruise ??= lastPanel;
        bool locked = vision.Locked(f), combat = hits.Contains("combat"), blocked = hits.Contains("overlay");
        if ((locked || combat) && !Fighting) Release();
        Fighting = locked || combat;
        if (blocked) Release();
        phase(Fighting ? "战斗" : blocked ? "等待遮挡消失" : current switch
        {
            Teleport target => $"核对落点 · 偏差 {double.Hypot(pose.X - target.LandingPos.X, pose.Y - target.LandingPos.Y):F1}",
            VerticalHold hold => $"{(hold.Direction == VerticalDirection.Up ? "上升" : "下降")} · 剩余 {patrol.RemainingDurationMs} ms",
            Takeoff => "确认起飞状态",
            _ => "巡航"
        });
        var posture = hits.Contains("airborne") ? FlightPosture.Airborne : hits.Contains("mounted")
            ? FlightPosture.MountedGround : hits.Contains("ground") ? FlightPosture.Ground : FlightPosture.Unknown;
        pulseFrame = current is FlyWaypoint && !blocked && !Fighting && !patrol.InCombat &&
            hits.Contains("flightControls") && input.IsHeld('W') ? f.ReceivedAt : 0;
        bool settling = pulse?.Settling(ms) == true && current is FlyWaypoint or VerticalHold &&
            !blocked && !Fighting && posture != FlightPosture.Airborne;
        if (posture == FlightPosture.Airborne) attempts = 0;
        var landed = current is Teleport tp && double.Hypot(pose.X - tp.LandingPos.X, pose.Y - tp.LandingPos.Y) <= 16 ? tp.TpId : null;
        long confirmed = 0;
        if (heldSince != 0 && current is VerticalHold h && input.IsHeld(VerticalKey(h)) && f.ReceivedAt > heldSince)
        {
            var elapsed = (long)Stopwatch.GetElapsedTime(heldSince, f.ReceivedAt).TotalMilliseconds;
            if (elapsed <= 200 && posture == FlightPosture.Airborne &&
                (hits.Contains("flightControls") || hits.Contains(h.Direction == VerticalDirection.Up ? "ascending" : "descending")))
                confirmed = elapsed;
            heldSince = f.ReceivedAt;
        }
        else heldSince = 0;
        if (!settling && !blocked && !Fighting && !patrol.InCombat && Stopwatch.GetElapsedTime(f.ReceivedAt).TotalMilliseconds <= 200)
        {
            profile.Observe(ms, FlightProfile.ReadSatiety(f, hits.Contains("flightControls")));
            if (Boosting && input.IsHeld(32) && input.IsHeld('W') && hits.Contains("flightControls") &&
                Stopwatch.GetElapsedTime(boostSince, f.ReceivedAt).TotalMilliseconds is > 0 and <= 200)
            {
                profile.CreditClimb(ms, Stopwatch.GetElapsedTime(boostSince, f.ReceivedAt).TotalSeconds, true);
                boostSince = f.ReceivedAt;
            }
            else
            {
                if (Boosting) StopClimb();
                profile.Update(ms, pose, current, posture, confirmed, cruise);
            }
            ObserveTerrain(ms, current, pose, camera, native, sigma, velocity, hits.Contains("flightControls"));
        }
        var correction = scans.Collect();
        if (save != null && vision.CanScan && current is Movement && !blocked && !Fighting && !patrol.InCombat &&
            Stopwatch.GetElapsedTime(f.ReceivedAt).TotalMilliseconds < 150)
        {
            var height = profile.Height(ms);
            scans.Offer(ms, () =>
            {
                var hits = vision.Scan(tracker, score >= .65, ms, f, pose.X, pose.Y, unitsPerPixel, mapId, id, ct, height);
                foreach (var hit in PatrolTask.UniqueHits(hits))
                    if (hit.MapId == mapId) save(hit);
                return tracker.TakeHeightReading();
            });
        }
        if (Stopwatch.GetElapsedTime(f.ReceivedAt).TotalMilliseconds > 200)
        {
            Release();
            phase($"等待新画面 · {current?.GetType().Name} · 帧龄 {Stopwatch.GetElapsedTime(f.ReceivedAt).TotalMilliseconds:F0} ms");
            return new(ms, mapId, null, FlightPosture.Unknown, Interrupted: true);
        }
        // Keep scanning through a party animation, but don't count a brief loss of
        // the flight keycaps as landing, arrival or evidence for another takeoff.
        if (settling)
        {
            Release();
            phase("切换角色 · 等待飞行界面恢复");
            return new(ms, mapId, null, FlightPosture.Unknown, Interrupted: true);
        }
        if (!Boosting && !Fighting && !blocked && current is FlyWaypoint && native && hits.Contains("flightControls") &&
            correction is { } reading && profile.CorrectHeight(ms, reading.Start, reading.End, reading.Z, 6))
            message("已根据固定巢穴的三次测距校正飞行高度");
        var shot = CapturedPoint;
        CapturedPoint = null;
        if (!automatic && !blocked && !Fighting && current is Movement && camera == null)
            phase("请在安全路段按 W 直行校正镜头");
        return new(ms, mapId, new(pose.X, pose.Y), posture,
            camera, cruise, confirmed, Obscured: blocked, LandedAt: landed, CapturedPoint: shot,
            Reticle: locked, CombatUi: combat,
            Native: native, Sigma: sigma, Velocity: velocity, Forward: input.IsHeld('W'),
            Height: profile.Height(ms), Satiety: profile.Ratio);
    }

    private void ObserveTerrain(long ms, RouteStep? current, RoutePoint pose,
        double? camera, bool native, double sigma, TerrainMotion.Velocity? v, bool controls)
    {
        bool straight = automatic && current is FlyWaypoint && controls && native && sigma is >= 0 and <= 3 &&
            camera.HasValue && input.IsHeld('W') && v != null && ms / 1000d - v.Time is >= -.002 and <= .6;
        if (straight && current is FlyWaypoint waypoint)
        {
            var bearing = Math.Atan2(waypoint.X - pose.X, waypoint.Y - pose.Y) * 180 / Math.PI;
            straight = Math.Abs(CameraCourse.Delta(bearing, camera!.Value)) <= 8;
        }
        if (!straight || v!.Mps > .8 || ms - lastStallSample > 200) stalledAt = -1;
        lastStallSample = ms;
        if (straight && v!.Mps <= .8 && stalledAt < 0) stalledAt = ms;
        stuck = stalledAt >= 0 && ms - stalledAt >= 800;

        bool eligible = terrainBoost && straight && FlightCorridor.Aligned(v, ms, camera!.Value) &&
            (!Boosting || input.IsHeld(32));
        if (!eligible) guard.Interrupt();
        wantBoost = eligible && map?.Patrol is { } data && profile.Height(ms) is double z &&
            guard.Climb(data, ms, pose, (FlyWaypoint)current!, camera!.Value, z, v!.Mps,
                FlightProfile.VerticalScale(patrol.ReferenceSpeed, profile.Ratio));
        if (Boosting && !wantBoost) StopClimb();
    }

    private void StopClimb()
    {
        input.KeyUp(32);
        boostSince = 0;
        profile.Release();
        guard.Interrupt();
    }

    private async Task<bool> EscapeHold(ushort key, int duration, Func<CancellationToken, Task<FrameSnapshot>> next,
        CancellationToken token)
    {
        long start = 0, previous = 0;
        try
        {
            while (true)
            {
                var frame = await next(token);
                var hits = vision.Read(frame, token, out _, hud: true, departure: true);
                if (!hits.Contains("flightControls") || hits.Overlaps(["combat", "overlay"]) || vision.Locked(frame) ||
                    Stopwatch.GetElapsedTime(frame.ReceivedAt).TotalMilliseconds > 200) return false;
                if (previous != 0)
                {
                    double dt = Stopwatch.GetElapsedTime(previous, frame.ReceivedAt).TotalSeconds;
                    if (!input.IsHeld(key) || dt is <= 0 or > .2) return false;
                    if (key == 32) profile.CreditClimb((long)(frame.ReceivedAt * (1000d / Stopwatch.Frequency)), dt, false);
                    if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= duration) return true;
                }
                token.ThrowIfCancellationRequested();
                input.Sustain(key);
                if (start == 0) start = Stopwatch.GetTimestamp();
                previous = start > frame.ReceivedAt ? start : frame.ReceivedAt;
            }
        }
        catch (FixTimeout) { return false; }
        finally { Release(); }
    }

    public async Task DispatchAsync(PatrolTask.Command cmd, Func<CancellationToken, Task> reanchor,
        Func<CancellationToken, Task<FrameSnapshot>> nextFrame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (cmd.Kind == PatrolTask.ActionKind.Brake)
        {
            Release();
            phase("航线终点 · 刹车");
            // Separate the tap from the previous continuous forward input.
            await Task.Delay(50, ct);
            await input.KeyTapAsync('W', ct, 45);
            return;
        }
        if (cmd.Kind == PatrolTask.ActionKind.Recover)
        {
            Release();
            if (cmd.Step is not Movement movement || cmd.Recovery == RecoveryStage.Recheck)
            {
                await Task.Delay(100, ct);
                return;
            }
            if (cmd.Recovery == RecoveryStage.CorrectLocally)
            {
                if (automatic && escape && movement is FlyWaypoint && guard.TryEscape(lastStallSample, stuck))
                {
                    phase("直行受阻 · 上升退避");
                    if (await EscapeHold(32, 1000, nextFrame, ct))
                    {
                        await Task.Delay(150, ct);
                        await EscapeHold('S', 1800, nextFrame, ct);
                    }
                    await Task.Delay(250, ct);
                    patrol.ResetPositionEvidence();
                }
                else
                {
                    phase("局部脱困");
                    await actions.Unstick(movement, ct);
                }
            }
            else if (cmd.Recovery == RecoveryStage.Reanchor && automatic && !patrol.HasReanchored)
            {
                await reanchor(ct);
                patrol.ConfirmReanchor();
                message($"已重标定，重试航点 {patrol.Index + 1}");
            }
            else if (cmd.Recovery == RecoveryStage.Reanchor && automatic && movement is FlyWaypoint && patrol.HasReanchored)
            {
                // Stay on the original segment. A crossing or nearby return leg is not arrival evidence.
                if (lastRejoin != patrol.Index) { lastRejoin = patrol.Index; rejoinCount = 0; }
                if (++rejoinCount > 2) throw new InvalidDataException($"航点 {patrol.Index + 1} 两次停稳接回后仍受阻，保留当前航点");
                phase($"停稳复测航点 {patrol.Index + 1}");
                await Task.Delay(450, ct);
                await reanchor(ct);
                patrol.ConfirmReanchor();
            }
            else if (cmd.Recovery == RecoveryStage.Reanchor && automatic && patrol.TryAbandonBlockedPoint())
            {
                message($"航点 {patrol.Index} 持续受阻，已放弃该点并接回下一点");
            }
            else await Task.Delay(200, ct);
            return;
        }
        if (cmd.Kind == PatrolTask.ActionKind.Review)
        {
            input.MoveMouseRelative(30, 0);
            await actions.Attack(new CombatRotation.ReLock(), ct);
            return;
        }
        switch (cmd.Step)
        {
            case Movement:
                phase(Math.Abs(cmd.TurnDeg) > 45 ? $"转向 · 偏差 {cmd.TurnDeg:F0}°" : $"巡航 · 偏差 {cmd.TurnDeg:F0}°");
                actions.Move(cmd.TurnDeg);
                if (wantBoost && cmd.Step is FlyWaypoint && Math.Abs(cmd.TurnDeg) <= 8 && input.IsHeld('W'))
                {
                    phase("前方净空不足 · 飞行补升");
                    input.Sustain(32);
                    if (!Boosting) boostSince = Stopwatch.GetTimestamp();
                }
                else if (Boosting) StopClimb();
                if (pulse != null && cmd.Step is FlyWaypoint && cmd.Kind == PatrolTask.ActionKind.Execute)
                {
                    long now = Stopwatch.GetTimestamp();
                    bool horizontal = pulseFrame != 0 && Stopwatch.GetElapsedTime(pulseFrame, now).TotalMilliseconds <= 200 &&
                        Math.Abs(cmd.TurnDeg) <= 12 && !Boosting && !wantBoost && !stuck &&
                        input.IsHeld('W') && !input.IsHeld(32) && !input.IsHeld(17);
                    var keyPressed = await pulse.TryAsync((long)(now * (1000d / Stopwatch.Frequency)), horizontal,
                        k => input.KeyTapAsync(k, ct, 45));
                    if (keyPressed.HasValue) phase($"刷新探测 · 切换角色 {keyPressed}");
                }
                break;
            case Takeoff:
                Release();
                if (++attempts > 4) throw new InvalidDataException("起飞未确认");
                ushort key = mountKey ?? 32;
                phase(key == 32 ? "起飞 · 三击空格" : key == 9 ? "起飞 · 单按 Tab" : $"起飞 · 单按 {(char)key}");
                await actions.Launch(key, nextFrame, vision, ct);
                break;
            case VerticalHold h:
                input.Sustain(VerticalKey(h));
                if (heldSince == 0) heldSince = Stopwatch.GetTimestamp();
                break;
            default: throw new InvalidOperationException("Unsupported patrol command");
        }
    }
}
