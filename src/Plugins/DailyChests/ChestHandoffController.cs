using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Plugins.DailyChests;

/// <summary>Uses the activity's session and segments. Reset is per checkpoint, Dispose is per run.</summary>
public sealed class ChestHandoffController : IChestHandoffController, IDisposable
{
    private readonly GameSession _game;
    private readonly AtlasInfo _atlas;
    private readonly IReadOnlyList<PlannedChestSegment> _segments;
    private readonly IChestPerceptionEngine _vision;
    private readonly IChestCheckpointPolicy _policy;
    private readonly ChestHandoffOptions _options;
    private readonly TurnCalibration _turn;
    private readonly BossEscapeGuard _bossGuard = new();
    internal BossBarOptions BossBar => (_vision as ChestPerceptionEngine)?.BossBar ?? BossBarOptions.Default;
    internal void ResetBossGuard() => _bossGuard.Reset();
    private static readonly string[] Directions = ["forward", "right", "backward", "left"];

    private ChestCheckpointSpec _spec = null!;
    private PlannedChestSegment _segment = null!;
    private ChestOutcome? _outcome;
    private HandoffStage _stage;
    private long _start, _ready, _lastSequence, _lastStamp, _recoverAt, _flyingSince, _launchAt, _source;
    private long _dashStart, _dismountAt, _walkStart, _noCameraSince, _mountUnknownSince, _waitSince, _lastWaitLog, _lastCombatLog;
    private double _z, _returnZ, _sweepBestScore, _dashBestDist, _walkBestDist;
    private ChestDetectionBox? _sweepBestBox;
    private double[] _angles = [];
    private int _angle, _angleTurns, _nudge, _jump, _attempts, _dismountTries, _walkHops, _walkStalls, _blindAngle, _dashLimitMs;
    private string _waitReason = "";
    private bool _dashing, _dashDone, _landed, _dismountSent, _interacting, _settling;
    private WorldPoint _position;
    private ChestPoint3D Chest => _spec.ChestPosition;
    private double TargetZ => Chest.Z + _spec.ViewpointAltitudeAboveChestMeters;
    private HandoffStepResult Pending => new(false, _stage);

    public ChestHandoffController(GameSession game, AtlasInfo atlas, IReadOnlyList<PlannedChestSegment> segments,
        IChestPerceptionEngine vision, IChestCheckpointPolicy policy, ChestHandoffOptions? options = null,
        TurnCalibration? turn = null)
    {
        _options = options ?? new();
        _options.Validate();
        (_game, _atlas, _segments, _vision, _policy) = (game, atlas, segments, vision, policy);
        _turn = turn ?? new(game.Settings.TurnProfile());
    }

    public void Dispose() => _vision.Dispose();

    public void Reset()
    {
        ResetBossGuard();
        _policy.Reset();
        _outcome = null;
        _stage = HandoffStage.Idle;
        _ready = _recoverAt = _flyingSince = _launchAt = _dashStart = _dismountAt = _walkStart = 0;
        _noCameraSince = _mountUnknownSince = _waitSince = _lastWaitLog = _lastCombatLog = 0;
        _lastSequence = _lastStamp = -1;
        _source = -1;
        _sweepBestScore = 0;
        _dashBestDist = _walkBestDist = double.PositiveInfinity;
        _sweepBestBox = null;
        _angle = _angleTurns = _nudge = _jump = _attempts = _dismountTries = _walkHops = _walkStalls = _dashLimitMs = 0;
        _blindAngle = -1;
        _waitReason = "";
        _dashing = _dashDone = _landed = _dismountSent = _interacting = _settling = false;
        // Keep the popup watermark until the next run, including during transit.
    }

    public void Begin(ChestCheckpointSpec spec, WorldPoint arrivalPosition, long nowMs)
    {
        spec.Validate();
        Reset();
        _spec = spec;
        _position = arrivalPosition;
        _start = nowMs;
        _segment = _segments.FirstOrDefault(s =>
            s.CheckpointsByWaypointIndex.TryGetValue(spec.WaypointIndex, out var checkpoint) && checkpoint == spec)
            ?? throw new DataError("dailyChests.invalidSpec");
        double? arrival = CaveTouchdownResetSpec.ArrivalZ(_segment, spec.WaypointIndex, _options.Flight);
        if (!arrival.HasValue)
        {
            var points = _segment.Route.Points;
            double? origin = _options.TakeoffGroundZ?.Invoke(_segment);
            if (!origin.HasValue && _game.NavMesh?.TryGroundHeight(_atlas, points[0].Position, out float ground) == true)
                origin = ground;
            if (origin is { } z && double.IsFinite(z))
                arrival = ChestFlightMath.ArrivalZ(z, points.AsSpan(0, spec.WaypointIndex + 1), _options);
        }
        _z = _returnZ = arrival ?? double.NaN;
        _angles = ChestFlightMath.Sweep(Geometry.Bearing(arrivalPosition, Chest.ToWorld2D()),
            _options.SweepStepDeg, spec.ForceApproach || !_options.SweepFullCircle).ToArray();
        _stage = HandoffStage.AdjustAltitudeAndSettle;
    }

    public ValueTask<HandoffStepResult> AdvanceAsync(Frame frame, Scene scene, WorldPoint currentPosition,
        RunContext run, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Advance(frame, scene, currentPosition, run, cancel));
    }

    private HandoffStepResult Advance(Frame frame, Scene scene, WorldPoint currentPosition,
        RunContext run, CancellationToken cancel)
    {
        long now = run.NowMs;
        if (_stage is HandoffStage.Idle or HandoffStage.Complete) throw new DataError("dailyChests.handoffInactive");
        // Check before cooldowns, dash, combat and recovery. A candidate suspends further inputs.
        bool boss = scene.FrameId == frame.Sequence && scene is { Page: "ap.world", Overlay: null } &&
            _game.IsCurrent(frame) && ChestPerceptionEngine.DetectBossHpBar(frame, BossBar).Hit;
        if (_bossGuard.Observe(frame.CaptureId, frame.Sequence, boss, BossBar))
        {
            run.Release();
            run.Log.Add(BossEscapeGuard.StatusKey, $"{_spec.ChestId} wp={_spec.WaypointIndex} stage={_stage}");
            _stage = HandoffStage.Complete;
            return BossEscapeGuard.Escape((now - _start) / 1000.0);
        }
        if (boss) return Pending;
        if (!double.IsFinite(_z))
        {
            _outcome = Review("missing_takeoff_altitude", now);
            return Finish(run, false);
        }
        if (_stage != HandoffStage.RecoverFlight && now - _start >= _spec.MaxStaySeconds * 1000)
            return Exit(run, Review("checkpoint_timeout", now));
        if (_stage == HandoffStage.RecoverFlight && now - _recoverAt >= _options.RecoveryBudgetMs)
            return Finish(run, false);
        if (_source != frame.CaptureId)
        {
            _source = frame.CaptureId;
            _lastSequence = _lastStamp = -1;
            _flyingSince = 0;
            _dashing = false;
        }
        if (now < _ready) return Pending;
        if (frame.CapturedMs < _ready || scene.FrameId != frame.Sequence ||
            frame.Sequence > 0 && frame.Sequence <= _lastSequence || frame.CapturedMs <= _lastStamp)
        {
            LogWait(run, now, frame.CapturedMs < _ready ? "frame_before_ready" : "stale_frame", scene, null);
            return Pending;
        }
        if (scene.Page != "ap.world" || scene.Overlay != null || !_game.IsCurrent(frame))
        {
            LogWait(run, now, scene.Overlay != null ? $"overlay:{scene.Overlay}" : $"page:{scene.Page}", scene, null);
            return Pending;
        }
        (_lastSequence, _lastStamp) = (frame.Sequence, frame.CapturedMs);
        if (run.Live.Pose.HasValue) _position = currentPosition;

        if (_stage == HandoffStage.AdjustAltitudeAndSettle)
        {
            if (scene.Flying && Adjust(run, TargetZ)) { ClearWait(); return Pending; }
            if (!_settling)
            {
                ClearWait();
                _settling = true;
                _ready = now + _options.SettleMs;
                return Pending;
            }
            ClearWait();
            _stage = HandoffStage.SweepVisual;
        }
        if (_stage == HandoffStage.RecoverFlight)
            return Recover(frame, scene, run, cancel);

        if (_stage == HandoffStage.SweepVisual)
        {
            if (scene.CameraDeg is { } camera)
            {
                _noCameraSince = 0;
                double yaw = Geometry.Turn(camera, _angles[_angle]);
                if (Math.Abs(yaw) > _options.AimToleranceDeg)
                {
                    int turnLimit = _angle == 0
                        ? Math.Max(_options.MaxSweepTurnsPerAngle, 6)
                        : _options.MaxSweepTurnsPerAngle;
                    if (_angleTurns < turnLimit)
                    {
                        _angleTurns++;
                        ClearWait();
                        return Turn(run, yaw);
                    }
                    run.Log.Add("dailyChests.wait", $"{_spec.ChestId} stage={_stage} reason=turn_cap angle={_angle}/{_angles.Length} yaw={yaw:F0}");
                }
            }
            else
            {
                if (_noCameraSince == 0) _noCameraSince = now;
                if (now - _noCameraSince < _options.CameraMissingFallbackMs)
                {
                    LogWait(run, now, "no_camera", scene, null);
                    return Pending;
                }
                if (_blindAngle != _angle)
                {
                    _blindAngle = _angle;
                    double delta = _angle == 0
                        ? _options.SweepStepDeg
                        : Geometry.Turn(_angles[_angle - 1], _angles[_angle]);
                    if (Math.Abs(delta) < _options.AimToleranceDeg) delta = _options.SweepStepDeg;
                    run.Log.Add("dailyChests.wait", $"{_spec.ChestId} stage={_stage} reason=blind_turn angle={_angle}/{_angles.Length} delta={delta:F0}");
                    ClearWait();
                    return Turn(run, delta);
                }
            }
        }
        // After landing or once one-shot air dash is underway, skip heavy YOLO and poll HUD/F-prompt at full frame rate.
        bool hudOnly = _stage == HandoffStage.ApproachAndInteract && !_interacting && (!scene.Flying || _dashing || _dashDone);
        var snap = hudOnly && _vision is ChestPerceptionEngine engine
            ? engine.Inspect(frame, scene, now, detectObjects: false)
            : _vision.Inspect(frame, scene, now);
        cancel.ThrowIfCancellationRequested();
        if (snap.FrameSequence != frame.Sequence || !_game.IsCurrent(frame))
        {
            LogWait(run, now, "snap_mismatch", scene, snap);
            return Pending;
        }
        if (_stage == HandoffStage.SweepVisual)
        {
            if (_vision is ChestPerceptionEngine pe)
            {
                foreach (var (isMimic, box) in pe.Detections)
                {
                    if (!isMimic && box.Confidence > _sweepBestScore)
                    {
                        _sweepBestScore = box.Confidence;
                        _sweepBestBox = box;
                    }
                }
            }
            if (snap.BestChest is { } bc && bc.Confidence > _sweepBestScore)
            {
                _sweepBestScore = bc.Confidence;
                _sweepBestBox = bc;
            }
            if (snap.BestChest is null && !snap.InteractPromptVisible)
            {
                if (snap.MountHudVisible is null && !scene.Flying)
                {
                    if (_mountUnknownSince == 0) _mountUnknownSince = now;
                    if (now - _mountUnknownSince < _options.MountUnknownLimitMs)
                    {
                        LogWait(run, now, "mount_unknown", scene, snap);
                        return Pending;
                    }
                }
                else _mountUnknownSince = 0;
                ClearWait();
                _angleTurns = 0;
                if (++_angle < _angles.Length) return Pending;
                string bestInfo = _sweepBestBox is { } b ? $"{b.Confidence:F2}@({b.CenterX:F2},{b.CenterY:F2})" : "none";
                run.Log.Add("dailyChests.sweep", $"{_spec.ChestId} maxChest={bestInfo} force={_spec.ForceApproach}");
                if (!_spec.ForceApproach)
                    return Exit(run, new(ChestOutcomeStatus.Empty, RecoveryHint.InPlaceMounted, "sweep_empty",
                        ElapsedSeconds: (run.NowMs - _start) / 1000.0));
            }
            else
            {
                ClearWait();
                string hitInfo = snap.BestChest is { } hb ? $"{hb.Confidence:F2}@({hb.CenterX:F2},{hb.CenterY:F2})" : "prompt";
                run.Log.Add("dailyChests.sweep", $"{_spec.ChestId} hit={hitInfo}");
            }
            _stage = HandoffStage.ApproachAndInteract;
        }

        bool walking = !scene.Flying && snap.MountHudVisible == false;
        bool located = false;
        if (!_interacting || walking && !_landed)
        {
            located = Locate(frame, scene, run, cancel);
            if (located && walking) CalibrateStanding();
        }
        cancel.ThrowIfCancellationRequested();
        if (!_game.IsCurrent(frame)) return Pending;
        if (_interacting)
        {
            ClearWait();
            return Interact(frame, scene, snap, run);
        }
        if (_dashing)
        {
            if (snap.InteractPromptVisible)
            {
                _dashing = false;
                _dashDone = true;
                run.Release();
                run.Log.Add("dailyChests.dash", $"{_spec.ChestId} stop reason=prompt elapsed={(now - _dashStart) / 1000.0:F2}s");
                if (scene.Flying)
                    return Key(run, "backward", _options.BrakeMs, _options.PromptBrakeSettleMs);
                return Pending;
            }
            return ContinueDash(scene, located, run);
        }
        if (snap.InteractPromptVisible)
        {
            ClearWait();
            return Interact(frame, scene, snap, run);
        }
        if (!located)
        {
            LogWait(run, now, "no_locate", scene, snap);
            return Pending;
        }
        if (walking)
        {
            ClearWait();
            return WalkAndNudge(scene, run);
        }
        if (_dismountSent)
        {
            if (now - _dismountAt >= _options.DismountRetryMs && _dismountTries < 3)
            {
                _dismountSent = false;
                return Dismount(run);
            }
            LogWait(run, now, "await_dismount", scene, snap);
            return Pending;
        }
        if (!scene.Flying && snap.MountHudVisible != true)
        {
            LogWait(run, now, "mount_hud_unknown", scene, snap);
            return Pending;
        }
        return Approach(scene, snap, run);
    }

    private bool Locate(Frame frame, Scene scene, RunContext run, CancellationToken cancel)
    {
        var fix = _game.Locator?.LocateMini(frame, scene, _position, token: cancel);
        if (fix is not { Ambiguous: false, Position: { } point } || !_game.IsCurrent(frame)) return false;
        _position = point;
        run.Measure(point, fix.Score);
        return true;
    }

    private void CalibrateStanding()
    {
        _landed = true;
        var grid = _game.NavMesh;
        double? ground = grid?.TryGroundHeight(_atlas, _position, out float g) == true ? g : null;
        // The surface grid can represent the mountain above a cave, even on a confirmed landing.
        if (_segment.TouchdownResetsByWaypointIndex != null &&
            (ground is not { } z || !double.IsFinite(z) || Math.Abs(z - Chest.Z) > _options.SurfaceToleranceMeters))
        {
            _z = Chest.Z;
            return;
        }
        if (grid == null) return;
        double? obstacle = grid.TryObstacleHeight(_atlas, _position, out float o) ? o : null;
        double expected = _position.DistanceTo(Chest.ToWorld2D()) <= _spec.ApproachRadiusMeters + _options.DismountLeadMeters
            ? Chest.Z : _z;
        _z = ChestFlightMath.StandingZ(ground, obstacle, expected, _options.SurfaceToleranceMeters) ?? _z;
    }

    private HandoffStepResult Approach(Scene scene, ChestPerceptionSnapshot snap, RunContext run)
    {
        if (scene.Flying)
        {
            if (_dashDone) return Dismount(run);
            double distance = _position.DistanceTo(Chest.ToWorld2D());
            if (distance <= _options.DashStopRadiusMeters)
            {
                _dashDone = true;
                return Dismount(run);
            }
            if (snap.BestChest is { } target)
            {
                _noCameraSince = 0;
                double offset = (target.CenterX - .5) * _options.HorizontalFovDeg;
                if (Math.Abs(offset) > _options.AimToleranceDeg) { ClearWait(); return Turn(run, offset); }
            }
            else if (scene.CameraDeg is { } camera)
            {
                _noCameraSince = 0;
                double yaw = Geometry.Turn(camera, Geometry.Bearing(_position, Chest.ToWorld2D()));
                if (Math.Abs(yaw) > _options.AimToleranceDeg) { ClearWait(); return Turn(run, yaw); }
            }
            else
            {
                if (_noCameraSince == 0) _noCameraSince = run.NowMs;
                if (run.NowMs - _noCameraSince < _options.CameraMissingFallbackMs)
                {
                    LogWait(run, run.NowMs, "approach_no_camera", scene, snap);
                    return Pending;
                }
            }
            ClearWait();
            _dashing = true;
            _dashStart = run.NowMs;
            _dashBestDist = distance;
            _dashLimitMs = Math.Clamp(
                (int)Math.Ceiling(1200 + (distance / _options.MountedMetersPerSecond) * 1000),
                _options.DashMaxMs,
                6500);
            run.Send(new(InputKind.Hold, _game.Settings.Bindings["forward"], _options.DashPulseMs));
            run.Log.Add("dailyChests.dash", $"{_spec.ChestId} start dist={distance:F1}m max={_dashLimitMs}ms");
            return Pending;
        }
        if (!_landed)
        {
            CalibrateStanding();
            _ready = run.NowMs + _options.LandingSettleMs;
            return Pending;
        }
        return Dismount(run);
    }

    private HandoffStepResult ContinueDash(Scene scene, bool located, RunContext run)
    {
        long now = run.NowMs;
        long elapsed = now - _dashStart;
        double distance = _position.DistanceTo(Chest.ToWorld2D());
        if (located && distance < _dashBestDist) _dashBestDist = distance;

        string? stopReason = null;
        if (!scene.Flying) stopReason = "landed";
        else if (located && distance <= _options.DashStopRadiusMeters) stopReason = "arrived";
        else if (located && elapsed >= _options.DashMinOvershootMs && distance - _dashBestDist >= _options.DashOvershootMeters)
            stopReason = "overshoot";
        else if (elapsed >= (_dashLimitMs > 0 ? _dashLimitMs : _options.DashMaxMs)) stopReason = "max_time";

        if (stopReason != null)
        {
            _dashing = false;
            _dashDone = true;
            run.Release();
            run.Log.Add("dailyChests.dash", $"{_spec.ChestId} stop reason={stopReason} dist={distance:F1}m elapsed={elapsed / 1000.0:F2}s");
            if (scene.Flying)
                return Key(run, "backward", _options.BrakeMs, _options.BrakeSettleMs);
            return Pending;
        }
        // Keep W held seamlessly with rolling pulses without blocking frame observation.
        run.Send(new(InputKind.Hold, _game.Settings.Bindings["forward"], _options.DashPulseMs));
        return Pending;
    }

    private HandoffStepResult WalkAndNudge(Scene scene, RunContext run)
    {
        double distance = _position.DistanceTo(Chest.ToWorld2D());
        if (distance > 1.8 && _walkStalls < _options.ApproachStallLimit)
        {
            if (_walkStart == 0) _walkStart = run.NowMs;
            if (run.NowMs - _walkStart < _options.WalkApproachBudgetMs)
            {
                if (scene.CameraDeg is { } camera)
                {
                    double yaw = Geometry.Turn(camera, Geometry.Bearing(_position, Chest.ToWorld2D()));
                    if (Math.Abs(yaw) > _options.AimToleranceDeg * 2) return Turn(run, yaw);
                }
                if (_walkHops > 0)
                {
                    if (distance + _options.ApproachStallProgressMeters < _walkBestDist)
                    {
                        _walkBestDist = distance;
                        _walkStalls = 0;
                    }
                    else _walkStalls++;
                }
                else
                {
                    _walkBestDist = distance;
                    _walkStalls = 0;
                }
                if (_walkStalls < _options.ApproachStallLimit)
                {
                    _walkHops++;
                    int ms = (int)Math.Clamp(Math.Round((distance - 0.8) / _options.WalkMetersPerSecond * 1000), 180, _options.WalkMaxStepMs);
                    return Key(run, "forward", ms, _options.WalkSettleMs);
                }
            }
        }
        if (_nudge >= Directions.Length * _options.NudgeRounds)
            return Exit(run, Review("no_prompt_after_nudges", run.NowMs));
        return Key(run, Directions[_nudge++ % Directions.Length], _options.NudgeMs, _options.NudgeSettleMs);
    }

    private HandoffStepResult Dismount(RunContext run)
    {
        if (_dismountSent) return Pending;
        _dismountSent = true;
        _dismountAt = run.NowMs;
        _dismountTries++;
        run.Send(new(InputKind.Tap, _options.DismountKey, _options.TapMs));
        _ready = run.NowMs + _options.DismountSettleMs;
        return Pending;
    }

    private HandoffStepResult Interact(Frame frame, Scene scene, ChestPerceptionSnapshot snap, RunContext run)
    {
        if (!_interacting)
        {
            _policy.Begin(_spec, _start);
            _interacting = true;
        }
        var context = new ChestCheckpointContext(_spec.MapId, _segment.SegmentId, _segment.Route.Id,
            _spec.WaypointIndex, _spec.WaypointId, _spec.ChestId, _position, (run.NowMs - _start) / 1000.0,
            scene.HeadingDeg, scene.CameraDeg, scene.Mounted ? true : null, scene.Flying);
        var decision = _policy.Step(context, snap);
        switch (decision.Intent)
        {
            case ChestIntent.PressF when snap.InteractPromptVisible:
                run.Log.Add("dailyChests.interact", $"{_spec.ChestId} press=F fly={scene.Flying} mnt={snap.MountHudVisible}");
                return Key(run, "interact", _options.TapMs, 0);
            case ChestIntent.DismountT when snap.MountHudVisible == true || scene.Flying:
                run.Log.Add("dailyChests.combat", $"{_spec.ChestId} action=dismount_T note={decision.Note}");
                return Dismount(run);
            case ChestIntent.TurnYaw:
                return Turn(run, decision.YawDeltaDeg, decision.Phase == ChestPhase.Combat ? _options.CombatTurnSettleMs : _options.TurnSettleMs);
            case ChestIntent.NudgeWasd when snap.MountHudVisible == false && !scene.Flying:
                int faceMs = Math.Clamp((int)Math.Round(1000 * decision.HoldSeconds), 40, 150);
                run.Log.Add("dailyChests.combat", $"{_spec.ChestId} action=face_{decision.NudgeKey} ms={faceMs} note={decision.Note}");
                return Key(run, decision.NudgeKey switch { "A" => "left", "S" => "backward", "D" => "right", _ => "forward" }, faceMs, 70);
            case ChestIntent.CastSkillE when snap.MountHudVisible == false && !scene.Flying:
                run.Send(new(InputKind.Tap, _options.SkillEKey, _options.TapMs));
                _ready = run.NowMs + _options.TapMs + _options.SkillESettleMs;
                run.Log.Add("dailyChests.combat", $"{_spec.ChestId} action=cast_E note={decision.Note}");
                return Pending;
            case ChestIntent.AttackLmb when snap.MountHudVisible == false && !scene.Flying:
                int burst = (int)Math.Round(1000 * decision.AttackBurstSeconds);
                run.Send(new(InputKind.Click, DurationMs: burst, From: frame.Content.Center));
                _ready = run.NowMs + burst + _options.ClickHoverMs + _options.AttackCooldownMs;
                if (run.NowMs - _lastCombatLog >= 1500)
                {
                    _lastCombatLog = run.NowMs;
                    run.Log.Add("dailyChests.combat", $"{_spec.ChestId} action=attack_LMB ms={burst} note={decision.Note}");
                }
                return Pending;
            case ChestIntent.Finish when decision.Outcome is { } outcome:
                return Exit(run, outcome);
            default:
                return Pending;
        }
    }

    private bool Adjust(RunContext run, double goal)
    {
        int ms = ChestFlightMath.VerticalMs(goal - _z, _options);
        if (ms == 0) return false;
        Key(run, ms > 0 ? "jump" : "descend", Math.Abs(ms), 0);
        _z = ChestFlightMath.AfterPulse(_z, ms / 1000.0, _options.Flight);
        return true;
    }

    private HandoffStepResult Key(RunContext run, string binding, int duration, int settle)
    {
        var kind = binding == "interact" || binding == "jump" && duration == _options.TapMs
            ? InputKind.Tap : InputKind.Hold;
        run.Send(new(kind, _game.Settings.Bindings[binding], duration));
        _ready = run.NowMs + duration + settle;
        return Pending;
    }

    private HandoffStepResult Turn(RunContext run, double yaw, int? settleMs = null)
    {
        run.Send(new(InputKind.Turn, Value: Geometry.TurnPixels(yaw, _turn.PixelsPerDegree)));
        _ready = run.NowMs + (settleMs ?? _options.TurnSettleMs);
        return Pending;
    }

    private ChestOutcome Review(string reason, long now) =>
        new(ChestOutcomeStatus.Review, _landed ? RecoveryHint.OffMountDrifted : RecoveryHint.NearPointMounted,
            reason, ElapsedSeconds: (now - _start) / 1000.0);

    private HandoffStepResult Exit(RunContext run, ChestOutcome outcome)
    {
        _outcome = outcome;
        if (_spec.ExitPolicy == ChestExitPolicy.SegmentEndTeleport) return Finish(run, false);
        run.Release();
        _stage = HandoffStage.RecoverFlight;
        _dashing = false;
        _recoverAt = _ready = run.NowMs;
        return Pending;
    }

    private HandoffStepResult Recover(Frame frame, Scene scene, RunContext run, CancellationToken cancel)
    {
        long now = run.NowMs;
        if (scene.Flying)
        {
            if (_flyingSince == 0) _flyingSince = frame.CapturedMs;
            if (frame.CapturedMs - _flyingSince < _options.FlightConfirmMs) return Pending;
            if (Adjust(run, _returnZ)) return Pending;
            Locate(frame, scene, run, cancel);
            return Finish(run, true);
        }
        _flyingSince = 0;
        if (_jump == 3)
        {
            if (now - _launchAt < _options.LaunchTimeoutMs) return Pending;
            if (_attempts > _options.LaunchRetries) return Finish(run, false);
            _jump = 0;
            return Key(run, _attempts == 1 ? "backward" : "right", _options.EscapeMs, _options.LandingSettleMs);
        }
        if (_jump == 0)
        {
            if (!Locate(frame, scene, run, cancel)) return Pending;
            CalibrateStanding();
            cancel.ThrowIfCancellationRequested();
            _launchAt = run.NowMs;
            _attempts++;
        }
        _jump++;
        if (_jump < 3) return Key(run, "jump", _options.TapMs, _options.JumpIntervalMs - _options.TapMs);
        _z += _options.LaunchLiftMeters;
        return Key(run, "jump", _options.JumpHoldMs, 0);
    }

    private void ClearWait()
    {
        _waitSince = 0;
        _waitReason = "";
    }

    private void LogWait(RunContext run, long now, string reason, Scene scene, ChestPerceptionSnapshot? snap)
    {
        if (_waitReason != reason)
        {
            _waitReason = reason;
            _waitSince = now;
            return;
        }
        if (now - _waitSince < _options.WaitLogIntervalMs || now - _lastWaitLog < _options.WaitLogIntervalMs) return;
        _lastWaitLog = now;
        string cam = scene.CameraDeg is { } c ? $"{c:F0}" : "null";
        string mnt = snap?.MountHudVisible is { } m ? m.ToString() : "null";
        double dist = _position.DistanceTo(Chest.ToWorld2D());
        run.Log.Add("dailyChests.wait",
            $"{_spec.ChestId} stage={_stage} reason={reason} wait={(now - _waitSince) / 1000.0:F1}s fly={scene.Flying} cam={cam} mnt={mnt} dist={dist:F1}m");
    }

    private HandoffStepResult Finish(RunContext run, bool flying)
    {
        run.Release();
        _stage = HandoffStage.Complete;
        return new(true, _stage, _outcome, flying, !flying && _spec.ExitPolicy == ChestExitPolicy.InPlaceTakeoff);
    }
}
