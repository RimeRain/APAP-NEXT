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
    private static readonly string[] Directions = ["forward", "right", "backward", "left"];

    private ChestCheckpointSpec _spec = null!;
    private PlannedChestSegment _segment = null!;
    private ChestOutcome? _outcome;
    private HandoffStage _stage;
    private long _start, _ready, _lastSequence, _lastStamp, _recoverAt, _flyingSince, _launchAt, _source;
    private double _z, _returnZ;
    private double[] _angles = [];
    private int _angle, _nudge, _jump, _attempts, _touchdownMs;
    private bool _brake, _landed, _dismountSent, _interacting, _settling;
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
        _policy.Reset();
        _outcome = null;
        _stage = HandoffStage.Idle;
        _ready = _recoverAt = _flyingSince = _launchAt = 0;
        _lastSequence = _lastStamp = -1;
        _source = -1;
        _angle = _nudge = _jump = _attempts = _touchdownMs = 0;
        _brake = _landed = _dismountSent = _interacting = _settling = false;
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
        var points = _segment.Route.Points;
        double? origin = _options.TakeoffGroundZ?.Invoke(_segment);
        if (!origin.HasValue && _game.NavMesh?.TryGroundHeight(_atlas, points[0].Position, out float ground) == true)
            origin = ground;
        _z = _returnZ = origin is { } z && double.IsFinite(z)
            ? ChestFlightMath.ArrivalZ(z, points.AsSpan(0, spec.WaypointIndex + 1), _options)
            : double.NaN;
        _angles = ChestFlightMath.Sweep(Geometry.Bearing(arrivalPosition, Chest.ToWorld2D()),
            _options.SweepStepDeg, spec.ForceApproach).ToArray();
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
            _brake = false;
        }
        if (now < _ready || frame.CapturedMs < _ready || scene.FrameId != frame.Sequence ||
            frame.Sequence > 0 && frame.Sequence <= _lastSequence || frame.CapturedMs <= _lastStamp)
            return Pending;
        if (scene.Page != "ap.world" || scene.Overlay != null || !_game.IsCurrent(frame)) return Pending;
        (_lastSequence, _lastStamp) = (frame.Sequence, frame.CapturedMs);
        if (run.Live.Pose.HasValue) _position = currentPosition;

        if (_brake)
        {
            _brake = false;
            return Key(run, "backward", _options.BrakeMs, _options.BrakeSettleMs);
        }
        if (_stage == HandoffStage.AdjustAltitudeAndSettle)
        {
            if (scene.Flying && Adjust(run, TargetZ)) return Pending;
            if (!_settling)
            {
                _settling = true;
                _ready = now + _options.SettleMs;
                return Pending;
            }
            _stage = HandoffStage.SweepVisual;
        }
        if (_stage == HandoffStage.RecoverFlight)
            return Recover(frame, scene, run, cancel);

        if (_stage == HandoffStage.SweepVisual)
        {
            if (scene.CameraDeg is not { } camera) return Pending;
            double yaw = Geometry.Turn(camera, _angles[_angle]);
            if (Math.Abs(yaw) > _options.AimToleranceDeg) return Turn(run, yaw);
        }
        // After landing, only HUD, reward and pre-F HP evidence are needed until interaction.
        bool hudOnly = _stage == HandoffStage.ApproachAndInteract && !_interacting && !scene.Flying;
        var snap = hudOnly && _vision is ChestPerceptionEngine engine
            ? engine.Inspect(frame, scene, now, detectObjects: false)
            : _vision.Inspect(frame, scene, now);
        cancel.ThrowIfCancellationRequested();
        if (snap.FrameSequence != frame.Sequence || !_game.IsCurrent(frame)) return Pending;
        if (_stage == HandoffStage.SweepVisual)
        {
            if (snap.BestChest is null && !snap.InteractPromptVisible)
            {
                if (snap.MountHudVisible is null && !scene.Flying) return Pending;
                if (++_angle < _angles.Length) return Pending;
                if (!_spec.ForceApproach)
                    return Exit(run, new(ChestOutcomeStatus.Empty, RecoveryHint.InPlaceMounted, "sweep_empty",
                        ElapsedSeconds: (run.NowMs - _start) / 1000.0));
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
        if (_interacting || snap.InteractPromptVisible) return Interact(frame, scene, snap, run);
        if (!located) return Pending;
        if (walking)
        {
            if (_nudge >= Directions.Length * _options.NudgeRounds)
                return Exit(run, Review("no_prompt_after_nudges", run.NowMs));
            return Key(run, Directions[_nudge++ % Directions.Length], _options.NudgeMs, _options.NudgeSettleMs);
        }
        if (_dismountSent || snap.MountHudVisible != true) return Pending;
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
        if (_game.NavMesh is not { } grid) return;
        double? ground = grid.TryGroundHeight(_atlas, _position, out float g) ? g : null;
        double? obstacle = grid.TryObstacleHeight(_atlas, _position, out float o) ? o : null;
        double expected = _position.DistanceTo(Chest.ToWorld2D()) <= _spec.ApproachRadiusMeters + _options.DismountLeadMeters
            ? Chest.Z : _z;
        _z = ChestFlightMath.StandingZ(ground, obstacle, expected, _options.SurfaceToleranceMeters) ?? _z;
    }

    private HandoffStepResult Approach(Scene scene, ChestPerceptionSnapshot snap, RunContext run)
    {
        if (scene.Flying)
        {
            double distance = _position.DistanceTo(Chest.ToWorld2D());
            int duration = ChestFlightMath.ForwardMs(distance, _spec.ApproachRadiusMeters, _options);
            if (snap.BestChest is { } target)
            {
                double offset = (target.CenterX - .5) * _options.HorizontalFovDeg;
                if (Math.Abs(offset) > _options.AimToleranceDeg) return Turn(run, offset);
            }
            else if (duration > 0)
            {
                if (scene.CameraDeg is not { } camera) return Pending;
                double yaw = Geometry.Turn(camera, Geometry.Bearing(_position, Chest.ToWorld2D()));
                if (Math.Abs(yaw) > _options.AimToleranceDeg) return Turn(run, yaw);
            }
            if (duration > 0)
            {
                _brake = true;
                return Key(run, "forward", duration, 0);
            }
            // Descend to chest height first. Ground contact may precede this on a raised platform.
            if (_z > Chest.Z && Adjust(run, Chest.Z)) return Pending;
            if (_touchdownMs >= _options.TouchdownLimitMs)
                return Exit(run, Review("touchdown_unconfirmed", run.NowMs));
            int extra = Math.Min(_options.VerticalPulseMs, _options.TouchdownLimitMs - _touchdownMs);
            _touchdownMs += extra;
            _z = ChestFlightMath.AfterPulse(_z, -extra / 1000.0, _options.Flight);
            return Key(run, "descend", extra, _options.LandingSettleMs);
        }
        if (!_landed)
        {
            CalibrateStanding();
            _ready = run.NowMs + _options.LandingSettleMs;
            return Pending;
        }
        return Dismount(run);
    }

    private HandoffStepResult Dismount(RunContext run)
    {
        if (_dismountSent) return Pending;
        _dismountSent = true;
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
                return Key(run, "interact", _options.TapMs, 0);
            case ChestIntent.DismountT when snap.MountHudVisible == true:
                return Dismount(run);
            case ChestIntent.TurnYaw:
                return Turn(run, decision.YawDeltaDeg);
            case ChestIntent.AttackLmb when snap.MountHudVisible == false && !scene.Flying:
                int burst = (int)Math.Round(1000 * decision.AttackBurstSeconds);
                run.Send(new(InputKind.Click, DurationMs: burst, From: frame.Content.Center));
                _ready = run.NowMs + burst + _options.ClickHoverMs;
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

    private HandoffStepResult Turn(RunContext run, double yaw)
    {
        run.Send(new(InputKind.Turn, Value: Geometry.TurnPixels(yaw, _turn.PixelsPerDegree)));
        _ready = run.NowMs + _options.TurnSettleMs;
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
        _brake = false;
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

    private HandoffStepResult Finish(RunContext run, bool flying)
    {
        run.Release();
        _stage = HandoffStage.Complete;
        return new(true, _stage, _outcome, flying, !flying && _spec.ExitPolicy == ChestExitPolicy.InPlaceTakeoff);
    }
}
