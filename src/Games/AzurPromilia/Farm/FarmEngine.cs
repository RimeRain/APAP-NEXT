using Apap.Core;
using Apap.Games.AzurPromilia.Base;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia.Farm;

public enum FarmStep { Running, Done, Shiny, Review, Failed }

/// <summary>What the engine does once a mount, a landing, a fight or a recovery has finished.</summary>
internal enum Next { Line, FightOnTheWay, FightHere, RecoveryClimb }

/// <summary>
/// Runs one farm line. It starts at the first point, mounts, flies the remaining points and clears
/// each combat point, and stops at the first confirmed special kibo. One Step handles one frame;
/// routines that used to sleep are carried across steps by a script, so nothing here blocks.
/// </summary>
public sealed partial class FarmEngine : IDisposable
{
    private enum Mode { Origin, Travel, Mount, Land, Recover, Fight, Climb }
    private enum MountPhase { Check, Verify, Settled, AfterEscape, Confirm, LongHold, LongProbe }

    private readonly GameSession _game;
    private readonly Positioning _position;
    private readonly Settings _bindings;
    private readonly string[] _party;
    private readonly FarmSettings _settings;
    private readonly FarmVision _vision;
    private readonly FarmKeys _keys;
    private readonly ActionScript _script = new();
    private readonly FarmSteering _steering;
    private readonly TurnCalibration _calibration;
    private int _turnDx;
    private int _probe;
    private bool _probed;
    private double _probeYaw;
    // The turn that measures a sensitivity nobody has measured yet: far enough for the 3 degree compass.
    private const int ProbePixels = 240;
    private double _turnFrom, _loggedPpd;
    private long _turnLastAt;
    private readonly AngleSmoother _smoother = new();
    private readonly StuckDetector _stuck = new();
    private readonly FarmWaypoint[] _points;
    private readonly HashSet<int> _cleared = [];

    private bool _hasVelocity;

    /// <summary>Speed and direction from the last two accepted fixes, smoothed. A jump beyond the
    /// craft's speeds is a teleport or a bad fix: the estimate starts over.</summary>
    private void TrackVelocity(Frame frame)
    {
        long at = frame.CapturedMs;
        if (_lastFixMs > 0 && at > _lastFixMs)
        {
            double seconds = Math.Clamp((at - _lastFixMs) / 1000.0, 0.05, 1);
            var raw = new WorldPoint((_here.X - _lastFix.X) / seconds, (_here.Y - _lastFix.Y) / seconds);
            if (raw.DistanceTo(default) <= 40)
                _velocity = _hasVelocity
                    ? new(_velocity.X + .4 * (raw.X - _velocity.X), _velocity.Y + .4 * (raw.Y - _velocity.Y))
                    : raw;
            else _velocity = default;
            _hasVelocity = true;
        }
        if (at - _lastFixMs > 1200) _hasVelocity = false;
        (_lastFix, _lastFixMs) = (_here, Math.Max(at, _lastFixMs));
    }

    private Mode _mode;
    private long _seen = -1;
    private bool _located, _flying, _combo, _plateSeen;
    private WorldPoint _here;
    /// <summary>The measured position led forward by the measured velocity, for steering and arrival.</summary>
    private WorldPoint _steerHere;
    private WorldPoint _velocity;
    private WorldPoint _lastFix;
    private long _lastFixMs;
    private WorldPoint? _lastHere;
    private double? _yaw;
    private Target? _bar;
    private Target[] _plates = [];
    private PixelRect _content;

    private bool _airborne, _landed;
    private int _notFlyingStreak, _aggroStreak, _earlyStreak, _lostStreak;
    private long _lostSince;
    private long _lostGraceMs, _mountRetryAt, _combatCooldownUntil, _flightDashAt, _scanSwitchAt;
    private bool _slotTwo;
    private int _cruiseClimbMs;
    // Height is never measured. It is taken from the last point dealt with and compared with the
    // heights recorded ahead, which decides how long to climb before setting off.
    private double? _lastHeight, _launchHeight, _plannedPeak;
    private bool _descended;
    private readonly Queue<long> _climbDashes = new();
    private long _climbUntil, _climbStartedAt;
    private bool _climbInFlight;

    private WorldPoint? _previous;
    private double? _trusted;
    private double? _previousYaw;
    private int _glitchStreak, _cameraLockStreak, _appliedDx;
    private long _pointStartedAt, _lastTickAt;
    private double _pointStartDistance;
    private int _index = 1;

    private MountPhase _mountPhase;
    private Next _mountNext;
    private int _mountAttempt, _longAttempt, _probes;
    private bool _longDone, _fromLong;
    private long _mountAt, _mountStartedAt, _lostTickAt;

    private readonly LandingSettle _settle = new();
    private long? _landingCheckAt;
    private LandingScan? _landingScan;
    private Next _landNext;
    private int _landTries, _landZone;
    private long _landAt;

    private bool _lastEscape;
    private bool _remount;
    private long _recoveryStartedAt;

    /// <param name="start">Where the teleport in front of the line lands. The engine waits there for a measured position.</param>
    /// <param name="departure">The route's first point. Its teleport entrance and name are used to get there.</param>
    /// <exception cref="DataError">A line needs its start and at least one point to fly to.</exception>
    public FarmEngine(GameSession game, Settings bindings, IReadOnlyList<FarmWaypoint> points, WorldPoint? start,
        Waypoint? departure = null)
    {
        if (points.Count < 2) throw new DataError("farmShiny.lineTooShort");
        _game = game;
        _vision = new FarmVision(game.Settings.GameLocale);
        _bindings = bindings;
        _party = bindings.PartyKeys.Split(',');
        _settings = new FarmSettings();
        _keys = new FarmKeys(bindings.Bindings);
        _steering = new FarmSteering(_settings);
        // The estimate is the one the host keeps for this game and input channel. Every line, and the patrol
        // before it, learn into the same one, and the next launch starts from it.
        _calibration = game.Calibration;
        _points = [.. points];
        if (_points[0].Spatial != null) ConfigureFlight();
        _lastHeight = _points[1].HeightM;
        _position = new Positioning(game);
        // Every line opens with its teleport, wherever the player stands: the teleport is what puts the line at
        // its start, and the previous line often ends right beside it. The start is where the teleport lands,
        // which a boss node puts 41 to 69 m from its pin.
        _position.Reset(start, departure: departure, requireTeleport: true, landingToleranceM: _points[0].ToleranceM);
    }

    /// <summary>Points already dealt with. The first point is the start, so the count begins with the first flight.</summary>
    public int Index => _index - 1;
    /// <summary>Whether the line has left its start. One that gives up before that has done nothing.</summary>
    public bool Departed => _mode != Mode.Origin;
    // Where this line's goals start counting when it is one of several run one after another.
    public int GoalOffset { get; init; }
    public int Count => Math.Max(0, _points.Length - 1);
    public int SpotsCleared { get; private set; }
    public int SpotsSkipped { get; private set; }

    /// <summary>Set when the line stopped on a confirmed special kibo, with the last measured position.</summary>
    public SpecialHit? Shiny { get; private set; }
    public WorldPoint? ShinyAt { get; private set; }

    /// <summary>A confirmed special kibo: the frame it was seen on, the hit and the measured position.</summary>
    public event Action<Frame, SpecialHit, WorldPoint?>? SpecialFound;
    /// <summary>A mount that was given up, with the frame the failure was seen on.</summary>
    public event Action<Frame>? MountFailure;
    /// <summary>The position of a combat point that has been cleared of mobs.</summary>
    public event Action<WorldPoint>? SpotCleared;
    private readonly CombatGap _combatGap = new();
    private long _lastStepAt, _reviewStartedAt, _lastFixAt, _unsafeUntil;
    private bool _advancingBeforeLoss;
    private Frame? _picture;

    public async ValueTask<FarmStep> Step(Frame? frame, RunContext run, CancellationToken token)
    {
        _lastStepAt = run.NowMs;
        if (_mode == Mode.Fight && (_lastStepAt - _reviewStartedAt >= _settings.ReviewAfterS * 1000 ||
            _combatGap.Active && _combatGap.Expired(_lastStepAt)))
        {
            run.Release();
            run.Log.Add("farmShiny.reviewHud", $"elapsed={_lastStepAt - _reviewStartedAt}ms missing={_combatGap.MissingMs(_lastStepAt)}ms");
            return FarmStep.Review;
        }
        // The teleport panel of the line's start is expected here: without accepting it the session would close it.
        var scene = await _game.ObserveAsync(frame, run, token, seekMap: _position.InMap, acceptTeleport: _position.AwaitingDetail,
            inTransit: _position.InTransit(run.NowMs), position: _position, fighting: _mode == Mode.Fight).ConfigureAwait(false);
        if (_game.CombatViewMissing) return WaitForCombatView(run, run.Live.Page);
        if (frame is null || scene is null)
        {
            if (_mode == Mode.Land) _settle.Reset();
            if (_mode == Mode.Fight && _game.BlockedReason == "session.blocked")
            {
                run.Log.Add("farmShiny.reviewHud", run.Live.Overlay);
                return FarmStep.Review;
            }
            if (_game.BlockedReason is { } blocked) return Failed(run, blocked);
            // The session is handling a menu, a popup, a lost window or a loading screen, and has released the keys.
            InterruptHeight(run.NowMs);
            _script.Clear();
            _keys.Forget();
            _vision.ResetConfirm();
            return FarmStep.Running;
        }
        _picture = frame;
        long now = run.NowMs;
        if (frame.Sequence == _seen && _mode is Mode.Fight or Mode.Travel or Mode.Land) return FarmStep.Running;
        _content = frame.Content;
        bool watch = false;
        if (frame.Sequence != _seen)
        {
            _seen = frame.Sequence;
            _plateSeen = false;
            if (!Departed || scene.Page != "ap.world" || scene.Overlay != null || !_vision.Prepare(frame))
            {
                _vision.ResetConfirm();
                if (_mode == Mode.Fight && _fight == Stage.Search) return WaitForCombatView(run, "lock");
            }
            else watch = true;
        }
        _flying = scene.Flying;
        _yaw = scene.CameraDeg ?? scene.HeadingDeg;
        bool decisionDue = _mode != Mode.Fight || _fight != Stage.Loop || now - _loopAt >= DecisionMs;
        if (decisionDue && _mode is Mode.Travel or Mode.Fight)
        {
            var picture = _vision.Frame1080;
            _combo = picture is not null && ComboLabel.Visible(picture, _vision.Templates);
            Target[] bars = picture is null ? [] : EnemyBars.Detect(picture);
            _bar = bars.Length > 0 ? bars[0] : null;
            if (_combo || _bar != null) _unsafeUntil = now + 2500;
        }
        _inCombat = scene.InCombat;
        if (_inCombat || _mode == Mode.Fight) _unsafeUntil = now + 2500;
        if (_xyz && _game.IsCurrent(frame)) ObserveSpeed(frame, scene, run, token);
        var state = _position.Observe(frame, scene, run, token, tolerateMissing: _mode == Mode.Fight || _landingScan != null, panelHandled: _xyz);
        if (watch)
        {
            var scan = state == LocationState.Measured && _game.Scanner is { } scanner
                ? scanner.ScanFarm(frame, scene, _position.Position, run) : default;
            if (scan.Reused) _vision.ResetVotes();
            else if (_vision.Watch(scan.Candidate) is { Detected: true } hit)
                return Found(run, hit, scan.Fix ?? (state == LocationState.Measured ? _position.Position : _lastHere));
        }
        if (_mode == Mode.Fight)
        {
            if (state != LocationState.Measured) return WaitForCombatView(run, "position");
            if (_fight is Stage.Loop or Stage.Search)
            {
                _skills = _vision.Frame1080 is { } view ? SkillIcons.Read(view, decisionDue) : default;
                if (!_skills.HudVisible) return WaitForCombatView(run, "skills");
            }
            if (_combatGap.Active)
            {
                long gap = _combatGap.Reset(now);
                _spotStartedAt += gap;
                if (_fight == Stage.Search) _search.Delay(gap);
                _fightStartedAt += gap;
                (_absentTicks, _absentSince, _leashStreak, _hpFrames) = (0, null, 0, 0);
                run.Log.Add("farmShiny.hudBack", $"gap={gap}ms total={_combatGap.MissingMs(now)}ms");
            }
        }
        if (state == LocationState.Unavailable) return Failed(run, "nav.locationFailed", _position.AnchorAttempts);
        _located = state == LocationState.Measured;
        if (_located)
        {
            _lastHere = _here = _position.Position;
            _lastFixAt = frame.CapturedMs;
            TrackVelocity(frame);
        }
        _steerHere = _hasVelocity && _located
            ? FarmPath.Lead(_here, _velocity.X, _velocity.Y, run.NowMs - frame.CapturedMs, 30)
            : _here;
        run.Update(run.Live with { GoalIndex = GoalOffset + Math.Min(Index, Count),
            Target = _index < _points.Length ? _points[_index].Position : null });
        if (InterceptCombat(run, scene, now)) return FarmStep.Running;
        return _mode switch
        {
            Mode.Origin => Origin(run, scene, now),
            Mode.Travel => Travel(run, now),
            Mode.Mount => Mount(run, now),
            Mode.Land => Land(run, now, scene, frame.CapturedMs),
            Mode.Recover => Recover(run, now),
            Mode.Climb => Climb(run, now),
            _ => Fight(run, now),
        };
    }

    private FarmStep WaitForCombatView(RunContext run, string reason)
    {
        if (!_combatGap.Active)
        {
            run.Release();
            run.Log.Add("farmShiny.waitHud", reason);
        }
        _script.Clear();
        _keys.Forget();
        // Keep special detection alive when only the locator or skill strip is missing.
        if (_game.CombatViewMissing) _vision.ResetConfirm();
        if (!_combatGap.Expired(run.NowMs)) return FarmStep.Running;
        run.Log.Add("farmShiny.reviewHud", reason);
        return FarmStep.Review;
    }

    public void Interrupt(long releasedAt)
    {
        // Reset is called on resumption. Never carry a paused observation window into the next decision.
        long now = Environment.TickCount64;
        InterruptHeight(releasedAt);
        if (_verticalAt != 0) _verticalAt += Math.Max(0, now - releasedAt);
        _landingScan?.Resume(now);
        if (_mode == Mode.Land) ResetLandingCheck();
        if (_mode == Mode.Fight)
        {
            long credit = Math.Max(0, now - _lastStepAt) + _combatGap.Reset(_lastStepAt);
            _spotStartedAt += credit;
            if (_fight == Stage.Search) _search.Delay(credit);
            _fightStartedAt += credit;
            _reviewStartedAt = now;
            _combatGap.Restart();
            (_absentTicks, _absentSince, _leashStreak, _hpFrames) = (0, null, 0, 0);
        }
        if (_mode == Mode.Travel && _lastStepAt != 0)
        {
            _pointStartedAt += Math.Max(0, now - _lastStepAt);
            _lastTickAt = _lostTickAt = now;
            _stuck.RecoveryCompleted();
        }
        _advancingBeforeLoss = false;
        _lastFixAt = 0;
        ResetSteering();
        _script.Clear();
        _keys.Forget();
        _vision.ResetConfirm();
    }

    private FarmStep Origin(RunContext run, Scene scene, long now)
    {
        if (!_located || scene.Page != "ap.world" || _position.InMap || _position.InTransit(now)) return FarmStep.Running;
        if (_here.DistanceTo(_points[0].Position) > _points[0].ToleranceM) return Failed(run, "nav.originFar");
        if (_probe > 0) return Probe(run);
        // The sensitivity is a guess until it is measured, and a guess that is too small turns too little to be
        // measured on the way: the first stretch of the line is flown in a curve. It is measured here, on the
        // spot, once: a turn that never takes effect must not loop here.
        if (!_probed && _calibration.Estimate.Learned is null && _yaw is { } yaw)
        {
            _probed = true;
            (_probe, _probeYaw) = (1, yaw);
            run.Send(new(InputKind.Turn, Value: ProbePixels));
            _script.Wait(320);
            run.Status("farmShiny.turnProbe");
            return FarmStep.Running;
        }
        // The line opens on the first party slot.
        _departure = _xyz;
        ResetPoint(now);
        _script.Add(Slot(0), 150);
        StartMount(run, now, Next.Line);
        return FarmStep.Running;
    }

    /// <summary>A turn away and back. Each half is one measurement; two that agree are a saved calibration.</summary>
    private FarmStep Probe(RunContext run)
    {
        if (_script.Tick(run.NowMs, run)) return FarmStep.Running;
        if (_yaw is { } yaw)
        {
            _calibration.Observe(_probe == 1 ? ProbePixels : -ProbePixels, Geometry.Turn(_probeYaw, yaw));
            if (_probe == 1)
            {
                (_probe, _probeYaw) = (2, yaw);
                run.Send(new(InputKind.Turn, Value: -ProbePixels));
                _script.Wait(320);
                return FarmStep.Running;
            }
            if (Math.Abs(_calibration.PixelsPerDegree - _loggedPpd) >= 0.5)
                run.Log.Add("farmShiny.yawCalibrated", (_loggedPpd = _calibration.PixelsPerDegree).ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
        }
        _probe = 0;
        return FarmStep.Running;
    }

    private FarmStep Travel(RunContext run, long now)
    {
        if (!_located) return Lost(run, now);
        _lostStreak = 0;
        _lostTickAt = now;
        if (_script.Tick(now, run)) return FarmStep.Running;
        // Fighting blocks a takeoff; the line then continues on foot until the fight is over.
        if (!_landed && !_airborne && now >= _mountRetryAt && !_combo && _aggroStreak < 2)
        {
            StartMount(run, now, Next.Line);
            return FarmStep.Running;
        }
        var point = _points[_index];
        var (peak, along, _) = _xyz ? default : FarmPath.FlightProfile(_points, _index, _lastHere);
        if (_airborne && peak is { } high && _plannedPeak is { } planned && high - planned >= 3)
        {
            double rise = high - planned, reach = along > 1 ? along : 60;
            if (rise >= 18 && rise / Math.Max(18, reach) >= 0.35)
            {
                // A steep step of 18 m or more is climbed on the spot before the line goes on.
                run.Status("farmShiny.climb");
                var climb = FarmPath.PlanClimb(_settings, planned, high, 0.35, reach);
                _cruiseClimbMs = Math.Max(_cruiseClimbMs, (int)Math.Round(climb.CruiseS * 1000));
                _plannedPeak = high;
                _climbInFlight = true;
                _keys.Stop(run);
                return StartClimb(run, now, climb);
            }
            // A lower step is climbed while flying on.
            _cruiseClimbMs = Math.Min(5000, _cruiseClimbMs + (int)Math.Round(
                Math.Clamp((rise + 4) / Math.Max(2.5, _settings.CruiseClimbMps), 0.5, 4.5) * 1000));
            _plannedPeak = high;
        }
        // Four frames without the flight keys mean the mount is gone: continue on the ground.
        if (_airborne && !_flying && ++_notFlyingStreak >= 4)
        {
            run.Log.Add("farmShiny.mountLost");
            if (_xyz) return Failed(run, "nav.flightLost");
            FirstSlot(now, 0);
            _airborne = false;
            _cruiseClimbMs = 0;
            _notFlyingStreak = 0;
        }
        else if (_flying) _notFlyingStreak = 0;
        bool uncleared = point.Combat && !_cleared.Contains(_index);
        var target = point.Position;
        // Steering and arrival act on where the craft is now; progress truth stays measured.
        double distance = _steerHere.DistanceTo(target);

        // A fight on the way: the combo counter shows one, or a nameplate stands close to a combat point.
        if (now >= _combatCooldownUntil)
        {
            int zone = FarmPath.NearestCombatZone(_points, _index, _steerHere, _settings.EarlyEngageRadiusM);
            _aggroStreak = _bar is not null ? _aggroStreak + 1 : 0;
            bool aggro = _combo, early = false;
            var engage = _bar;
            // Nameplates are the costliest check. On the ground they are read near a combat point; in the
            // flight of a fighting module they are read anywhere along the line — the corridor is cleared
            // on the way, not only at the stops, which is how these lines were flown where they came from.
            // The first plate is the one nearest to the screen centre, so it alone tells whether any lies in the band.
            if (!aggro && (zone >= 0 && !_airborne || _airborne && _settings.CombatClear) &&
                Plates() is [{ } mob, ..] && mob.CenterX is >= 300 and <= 1620)
            {
                _earlyStreak++;
                if ((mob.Scale >= 0.72 && mob.Score >= 0.7) || _earlyStreak >= 2)
                {
                    early = true;
                    engage = mob;
                }
            }
            else _earlyStreak = 0;
            if (aggro || early)
            {
                _earlyStreak = _aggroStreak = 0;
                run.Status(aggro ? "farmShiny.aggro" : "farmShiny.engage");
                if (_airborne) StartLand(run, now, Next.FightOnTheWay, zone);
                else StartFight(run, now, zone >= 0 ? _points[zone].Position : _here, engage, true);
                return FarmStep.Running;
            }
        }

        double arrival = FarmPath.ArrivalRadius(point, _airborne, _landed, _settings);
        bool transit = !point.Combat && _index + 1 < _points.Length;
        var arrivalFix = _xyz ? _here : _steerHere;
        bool reached = transit && !_xyz ? FarmPath.ShouldAdvanceTransit(arrivalFix, point, _points[_index + 1], _airborne)
            : arrivalFix.DistanceTo(target) <= arrival;
        if (_xyz && AdjustHeight(run, reached) is { } adjusting) return adjusting;
        if (reached)
        {
            if (!uncleared)
            {
                if (transit) run.Status("farmShiny.pass");
                return Advance(run, now);
            }
            if (_airborne)
            {
                StartLand(run, now, Next.FightHere, _index);
            }
            else
            {
                run.Status("farmShiny.spot");
                StartFight(run, now, target, null, false);
            }
            return FarmStep.Running;
        }
        double timeout = FarmPath.EffectiveTimeout(point.TimeoutS, Math.Max(_pointStartDistance, distance));
        if (now - _pointStartedAt > timeout * 1000)
        {
            if (uncleared) SpotsSkipped++;
            run.Log.Add("farmShiny.pointTimeout", $"{distance:F0}");
            run.Status("farmShiny.pointTimeout");
            return Advance(run, now, false);
        }

        // Steering. A camera that ignored a large turn for four frames is locked; a middle click frees it.
        double dt = Math.Max(0.02, (now - _lastTickAt) / 1000.0);
        _lastTickAt = now;
        if (!_airborne && _yaw is { } raw && _previousYaw is { } before && Math.Abs(_appliedDx) >= 180)
        {
            if (Math.Abs(Geometry.Turn(before, raw)) >= 1.5) _cameraLockStreak = 0;
            else if (++_cameraLockStreak >= 4)
            {
                _cameraLockStreak = 0;
                run.Log.Add("farmShiny.cameraLocked", _appliedDx.ToString());
                run.Send(new(InputKind.Press, "middle", 55));
                _script.Wait(80);
                return FarmStep.Running;
            }
        }
        else _cameraLockStreak = 0;
        _previousYaw = _yaw;
        bool holdingForward = true;
        double yawError = 0;
        double? fused = FarmPath.FuseYaw(_yaw, _trusted, _previous, _here, _keys.Forward, _airborne, _appliedDx,
            _glitchStreak, out bool glitch);
        _glitchStreak = glitch ? _glitchStreak + 1 : 0;
        if (fused is { } trusted) _trusted = trusted;
        _previous = _here;
        // Pixels per degree are not assumed. Turns of one direction are summed until they pause, then
        // compared with the rotation the compass shows for them, once the camera has had time to follow.
        if (_turnDx != 0 && now - _turnLastAt >= 200)
        {
            if (!glitch && _yaw is { } turned && now - _turnLastAt <= 600 &&
                _calibration.Observe(_turnDx, Geometry.Turn(_turnFrom, turned)) &&
                Math.Abs(_calibration.PixelsPerDegree - _loggedPpd) >= 0.5)
                run.Log.Add("farmShiny.yawCalibrated", (_loggedPpd = _calibration.PixelsPerDegree).ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
            _turnDx = 0;
        }
        _appliedDx = 0;
        if (fused is { } smooth)
        {
            var command = _airborne
                ? _steering.Fly(_steerHere, target, smooth, glitch ? null : _yaw, now, _calibration.PixelsPerDegree)
                : _steering.Compute(_steerHere, target, _smoother.Update(smooth), dt, _calibration.PixelsPerDegree);
            yawError = command.YawErrorDeg;
            if (command.MouseDx != 0)
            {
                _appliedDx = Math.Clamp(command.MouseDx, -420, 420);
                run.Send(new(InputKind.Turn, Value: _appliedDx));
                if (glitch || _yaw is null || (_turnDx != 0 && Math.Sign(_turnDx) != Math.Sign(_appliedDx)))
                    _turnDx = 0;
                else
                {
                    if (_turnDx == 0) _turnFrom = _yaw.Value;
                    _turnDx += _appliedDx;
                    _turnLastAt = now;
                }
            }
            holdingForward = command.Forward;
        }
        _keys.Move(run, holdingForward, !_airborne && !_landed && _settings.AlwaysSprint);
        bool climbing = _airborne && holdingForward && _cruiseClimbMs > 0;
        _keys.SetClimb(run, climbing);
        if (climbing) _cruiseClimbMs = Math.Max(0, _cruiseClimbMs - (int)(dt * 1000));

        // Far from the flight target the party slot alternates to trigger the mount radar.
        if (_airborne && !_keys.Climb && !BlocksParty(_lastFixAt) && now - _scanSwitchAt >= (long)(_settings.FlightScanSwitchIntervalS * 1000))
        {
            double toTarget = Math.Max(distance, _steerHere.DistanceTo(_points[FarmPath.ChainEnd(_points, _index)].Position));
            switch (FarmPath.FlightScanSlot(_slotTwo, toTarget, _settings.FlightScanStopDistanceM))
            {
                case 1:
                    run.Send(Slot(0));
                    _slotTwo = false;
                    _scanSwitchAt = now;
                    break;
                case 2:
                    run.Send(Slot(1));
                    _slotTwo = true;
                    _scanSwitchAt = now;
                    break;
            }
        }
        // A dash is spent once the turn is settled and the flight has lasted over a second.
        if (_airborne && holdingForward && !_keys.Climb && Math.Abs(yawError) <= 18 && distance > arrival + 28 &&
            _stuck.ConsecutiveRecoveries == 0 && _keys.ForwardHeldMs(run) >= 1200 &&
            now - _flightDashAt >= (long)(_settings.FlightDashCooldownS * 1000))
        {
            run.Send(Tap("sprint", 65));
            _flightDashAt = now;
        }
        // A combat point well below the takeoff height: lose height first, so the landing is short.
        if (_airborne && uncleared && !_descended && distance <= 26 && distance > arrival + 2 &&
            _launchHeight is { } from && point.HeightM is { } to && from - to >= 8)
        {
            _descended = true;
            _keys.SetClimb(run, false);
            _cruiseClimbMs = 0;
            run.Status("farmShiny.approachDescend");
            run.Send(Hold("descend", (int)Math.Round(FarmPath.Descent(from - to) * 1000)));
            _lastTickAt = now;
            return FarmStep.Running;
        }
        var severity = _stuck.Update(_here, holdingForward, now / 1000.0, distance);
        if (severity != StuckSeverity.None)
        {
            // A completed escape is not evidence of failure. Give even the last side
            // a full measured progress window before abandoning the waypoint.
            if (_lastEscape && _stuck.ConsecutiveRecoveries > 1)
            {
                _keys.Stop(run);
                SpotsSkipped++;
                run.Log.Add("farmShiny.stuckSkip", (_index + 1).ToString());
                return Advance(run, now, false);
            }
            StartRecovery(run, now, severity, holdingForward);
            return FarmStep.Running;
        }
        run.Status(_airborne ? "farmShiny.fly" : "farmShiny.run");
        return FarmStep.Running;
    }

    private FarmStep Lost(RunContext run, long now)
    {
        _lostStreak++;
        if (_lostStreak == 1)
        {
            InterruptHeight(now, run);
            _advancingBeforeLoss = _keys.Forward && _airborne == _flying;
            _lostSince = now;
            _stuck.RecoveryCompleted(); // re-anchor on the next measurement; preserve escalation
        }
        if (_lostStreak == 12)
            run.Log.Add("farmShiny.locationLost", _lostStreak.ToString());
        _keys.Stop(run);
        // Eight frames may clear by themselves; after that a short step forward brings the minimap back.
        if (FarmGuard.Nudge(_lostStreak, now - _lostSince, _position.InMap, now < _unsafeUntil,
            _advancingBeforeLoss && _airborne == _flying && _lastFixAt != 0, now - _lastFixAt))
        {
            run.Status("farmShiny.locationNudge");
            run.Send(Hold("forward", 340));
            _script.Wait(340);
        }
        // The first twelve seconds of a loss do not count against the point's time limit.
        if (_lostGraceMs < 12000)
        {
            long credit = Math.Min(Math.Max(0, now - _lostTickAt), 12000 - _lostGraceMs);
            _pointStartedAt += credit;
            _lostGraceMs += credit;
        }
        _lostTickAt = now;
        return FarmStep.Running;
    }

    private FarmStep Advance(RunContext run, long now, bool passed = true)
    {
        if (!passed && _verticalAt != 0) return Failed(run, "nav.heightUnavailable");
        // A point that was dealt with is where the line's height is now assumed to be.
        if (passed && _points[_index].HeightM is { } height) _lastHeight = height;
        _index++;
        if (_index >= _points.Length)
        {
            run.Release();
            _keys.Forget();
            run.Update(run.Live with { GoalIndex = GoalOffset + Count, Target = null });
            run.Status("farmShiny.lineDone");
            return FarmStep.Done;
        }
        ResetPoint(now);
        return FarmStep.Running;
    }

    private void ResetPoint(long now)
    {
        _adjustments = 0;
        _pointStartedAt = now;
        _pointStartDistance = _lastHere is { } here ? here.DistanceTo(_points[_index].Position) : 0;
        _stuck.Reset();
        _landed = _descended = false;
        if (!_airborne) _cruiseClimbMs = 0;
        ResetSteering();
        _lostGraceMs = 0;
        _lostStreak = 0;
        _lostTickAt = now;
        _mountRetryAt = 0;
    }

    private void ResetSteering()
    {
        _steering.Reset();
        _turnDx = 0;
        _smoother.Reset();
        _glitchStreak = 0;
        _cameraLockStreak = 0;
        _previousYaw = null;
        _appliedDx = 0;
        _previous = null;
        _trusted = null;
    }

    // ---- Recovery ----

    private void StartRecovery(RunContext run, long now, StuckSeverity severity, bool holdingForward)
    {
        (_mode, _recoveryStartedAt) = (Mode.Recover, now);
        _lastEscape = RecoveryLadder.SkipsWaypoint(_airborne, severity, _stuck.ConsecutiveRecoveries);
        _script.Clear();
        if (_airborne)
        {
            InterruptHeight(now);
            run.Release();
            _keys.Forget();
            _cruiseClimbMs = 0;
            _flightDashAt = now;
            int attempt = _stuck.ConsecutiveRecoveries;
            run.Status(!holdingForward ? "farmShiny.stuckTurn" : attempt <= 2 ? "farmShiny.stuckFlight" : "farmShiny.stuckFlightSide");
            // From the third blocked flight on the escape sidesteps, to the left on every second point of the line.
            // Point 0 is the start, so the line's points are the even indices here.
            var routine = holdingForward ? RecoveryLadder.Flight(attempt, FarmGuard.Left(_index, attempt, 3)) : RecoveryLadder.TurnStall();
            _recoveryClimb = holdingForward;
            Play(routine);
            return;
        }
        if (severity == StuckSeverity.Mild)
        {
            run.Status("farmShiny.stuckGround");
            _keys.Move(run, true, false);
            Play(RecoveryLadder.Ground(severity));
            return;
        }
        _keys.Stop(run);
        if (!_landed)
        {
            // The jump did not get through: back off and take to the air instead.
            run.Status("farmShiny.stuckRemount");
            _script.Add(Hold("backward", (int)(RecoveryLadder.MountRetryBackS * 1000)), (int)(RecoveryLadder.MountRetryBackS * 1000));
            _remount = true;
            return;
        }
        run.Status("farmShiny.stuckGroundHard");
        // Do not renew forward while backing up. Start it with the sideways jump.
        var ground = RecoveryLadder.Ground(severity, FarmGuard.Left(_index, _stuck.ConsecutiveRecoveries, 2));
        _script.Play(ground, new(Hold, Tap, Drop), holdForward: true);
    }

    private void Play(RecoveryRoutine routine) => _script.Play(routine, new(Hold, Tap, Drop));

    private FarmStep Recover(RunContext run, long now)
    {
        _keys.Refresh(run);
        if (_script.Tick(now, run)) return FarmStep.Running;
        FinishRecoveryClimb(now);
        if (_remount)
        {
            _remount = false;
            StartMount(run, now, Next.RecoveryClimb);
            return FarmStep.Running;
        }
        _mode = Mode.Travel;
        _lastTickAt = now;
        _stuck.RecoveryCompleted();
        ResetSteering();
        _pointStartedAt += now - _recoveryStartedAt;
        return FarmStep.Running;
    }

    // ---- Shared ----

    /// <summary>The nameplates of the current frame, the one nearest to the screen centre first.</summary>
    private Target[] Plates()
    {
        if (!_plateSeen)
        {
            _plateSeen = true;
            var picture = _vision.Frame1080;
            _plates = picture is null || !_vision.NameplatesAvailable ? [] : Nameplates.Detect(picture, _vision.Templates);
        }
        return _plates;
    }

    private FarmStep Found(RunContext run, SpecialHit hit, WorldPoint? at)
    {
        run.Release();
        _script.Clear();
        _keys.Forget();
        Shiny = hit;
        ShinyAt = at;
        run.Log.Add(hit.Channel, hit.Confidence.ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
        run.Status(hit.Channel);
        if (_picture is { } picture) SpecialFound?.Invoke(picture, hit, at);
        return FarmStep.Shiny;
    }

    private FarmStep Failed(RunContext run, string key, string detail = "")
    {
        run.Release();
        _script.Clear();
        _keys.Forget();
        run.Fail(key, detail);
        return FarmStep.Failed;
    }

    /// <summary>A tap on a party slot. Its keys are key names of their own, not entries of the binding table.</summary>
    private InputAction Slot(int index) => new(InputKind.Tap, _party[Math.Min(index, _party.Length - 1)], 45);
    private InputAction Tap(string key, int holdMs) => new(InputKind.Tap, _bindings.Bindings[key], holdMs);
    private InputAction Hold(string key, int holdMs) => new(InputKind.Hold, _bindings.Bindings[key], holdMs);
    private InputAction Drop(string key) => new(InputKind.Release, _bindings.Bindings[key]);

    public void Dispose() => _vision.Dispose();
}
