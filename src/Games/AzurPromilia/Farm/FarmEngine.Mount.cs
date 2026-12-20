using Apap.Core;
using Apap.Games.AzurPromilia.Base;

namespace Apap.Games.AzurPromilia.Farm;

public sealed partial class FarmEngine
{
    private bool _recoveryClimb;
    private long _recoveryPartyAfter;

    private void FinishRecoveryClimb(long now)
    {
        if (!_recoveryClimb) return;
        _recoveryClimb = false;
        _recoveryPartyAfter = now + 400;
    }

    private bool BlocksParty(long capturedMs) =>
        capturedMs < _recoveryPartyAfter || _vertical.BlocksParty(capturedMs);

    // ---- Mounting ----

    private bool CheckingArrival => _departure && _position.Teleported && _mountPhase == MountPhase.Check;

    private void StartMount(RunContext run, long now, Next next)
    {
        (_mode, _mountNext) = (Mode.Mount, next);
        (_mountAttempt, _longAttempt, _longDone, _fromLong) = (1, 0, false, false);
        (_mountStartedAt, _mountPhase) = (now, MountPhase.Check);
        _keys.Stop(run);
    }

    private FarmStep Mount(RunContext run, long now)
    {
        if (_script.Tick(now, run)) return FarmStep.Running;
        // Let the teleport HUD settle before distinguishing an air arrival from a ground launch.
        if (_xyz && _mountPhase is (MountPhase.Check or MountPhase.AfterEscape or MountPhase.Confirm) &&
            !FreshFix(run.NowMs, _mountStartedAt + (CheckingArrival && !_flying ? (run.Live.Mounted ? 1800 : 450) : 0)))
            return now - _mountStartedAt > _points[_index].TimeoutS * 1000
                ? Failed(run, "nav.locationFailed") : FarmStep.Running;
        switch (_mountPhase)
        {
            case MountPhase.Check:
                if (_flying) return Mounted(run, now);
                return Launch(run, now);
            case MountPhase.Verify:
                // Allow the flight HUD to appear after the third jump.
                if (_flying) return Settled();
                if (now - _mountAt < 1050) return FarmStep.Running;
                var afterTap = Wheel();
                if (afterTap is { Slot: > 0 } open) return Choose(now, open, false);
                return NoMount(run, now);
            case MountPhase.AfterEscape:
                _mountAttempt++;
                if (_flying) return Mounted(run, now);
                return Launch(run, now);
            case MountPhase.Confirm:
                if (_flying) return Mounted(run, now);
                if (now - _mountAt < 750) return FarmStep.Running;
                if (!_fromLong) return NoMount(run, now);
                // A slot was chosen and nothing took off: repeat the jump sequence.
                (_fromLong, _mountAttempt) = (false, 1);
                return Launch(run, now);
            case MountPhase.LongHold:
                _probes = 0;
                _mountPhase = MountPhase.LongProbe;
                return FarmStep.Running;
            case MountPhase.LongProbe:
                // The wheel only opens once the key is released, so it is looked for over the next second and a half.
                var opened = Wheel();
                if (opened is { Slot: > 0 } slot) return Choose(now, slot, true);
                if (opened is not null) return MountFailed(run, "farmShiny.noFlyingMount");
                if (++_probes < 7)
                {
                    _script.Wait(200);
                    return FarmStep.Running;
                }
                if (_longAttempt >= 2) return MountFailed(run, "farmShiny.mountFailed");
                _longAttempt++;
                _script.Wait(250);
                LongPress(now);
                return FarmStep.Running;
            default:
                return Mounted(run, now);
        }
    }

    private FarmStep Launch(RunContext run, long now)
    {
        if (_xyz && !RecordGround(run)) return Failed(run, "nav.heightUnavailable");
        TripleJump(run, now);
        return FarmStep.Running;
    }

    private void TripleJump(RunContext run, long now)
    {
        for (int i = 0; i < 2; i++) _script.Add(Tap("jump", TakeoffTiming.TapMs), TakeoffTiming.IntervalMs);
        _script.Add(Tap("jump", TakeoffTiming.HoldMs), TakeoffTiming.HoldMs);
        _script.Tick(now, run);
        _mountAt = now + 2 * TakeoffTiming.IntervalMs + TakeoffTiming.HoldMs;
        _mountPhase = MountPhase.Verify;
    }

    private FarmStep Settled()
    {
        _script.Wait(260);
        _mountPhase = MountPhase.Settled;
        return FarmStep.Running;
    }

    private FarmStep NoMount(RunContext run, long now)
    {
        if (_mountAttempt < 3)
        {
            // Step away from whatever blocks the mount: backwards first, then sideways.
            run.Send(Hold(_mountAttempt == 1 ? "backward" : "right", 520));
            _script.Wait(640);
            _mountPhase = MountPhase.AfterEscape;
            return FarmStep.Running;
        }
        // Without the wheel title the wheel cannot be read, so the three presses are trusted.
        if (_vision.Templates.WheelHeader is null) return Mounted(run, now);
        if (_longDone) return MountFailed(run, "farmShiny.mountFailed");
        (_longDone, _longAttempt) = (true, 1);
        LongPress(now);
        return FarmStep.Running;
    }

    private void LongPress(long now)
    {
        _script.Add(Hold("mount", 800), 800);
        _mountPhase = MountPhase.LongHold;
    }

    private FarmStep Choose(long now, Wheel slot, bool fromLong)
    {
        // The wheel is laid out in 1080p coordinates.
        var at = new Pixel(_content.X + (int)Math.Round(slot.CentreX * _content.Width / 1920.0),
            _content.Y + (int)Math.Round(slot.CentreY * _content.Height / 1080.0));
        int wait = fromLong ? 460 : 320;
        _script.Add(new(InputKind.Click, From: at), wait);
        _mountAt = now + wait;
        _fromLong = fromLong;
        _mountPhase = MountPhase.Confirm;
        return FarmStep.Running;
    }

    private Wheel? Wheel()
    {
        var picture = _vision.Frame1080;
        return picture is null ? null : MountWheel.Read(picture, _vision.Templates);
    }

    private FarmStep Mounted(RunContext run, long now)
    {
        if (_xyz && !_flying) return MountFailed(run, "farmShiny.mountFailed");
        bool recovery = _mountNext == Next.RecoveryClimb;
        (_airborne, _notFlyingStreak, _slotTwo) = (true, 0, false);
        _flightDashAt = _scanSwitchAt = now;
        _stuck.Reset();
        ResetSteering();
        if (_xyz) return BeginFlight(run, now, recovery);
        // The height now is assumed to be that of the last point dealt with. The stretch ahead ends at
        // its next combat point: the rise to its highest point decides how long to climb before setting off.
        var (peak, along, _) = FarmPath.FlightProfile(_points, _index, _lastHere);
        double? target = peak ?? _points[_index].HeightM;
        double reach = along > 1 ? along : _lastHere is { } from ? from.DistanceTo(_points[_index].Position) : 0;
        _launchHeight = _lastHeight;
        double?[] known = [target, _launchHeight];
        _plannedPeak = known.Any(height => height.HasValue) ? known.Max() : null;
        var climb = FarmPath.PlanClimb(_settings, _launchHeight, target, recovery ? RecoveryLadder.MountHopS : null, reach);
        _cruiseClimbMs = (int)Math.Round(climb.CruiseS * 1000);
        _climbInFlight = false;
        return StartClimb(run, now, climb);
    }

    /// <summary>Holds the climb key for the planned time. A long climb taps sprint 130 ms in, and again 6.1 s later.</summary>
    private FarmStep StartClimb(RunContext run, long now, ClimbPlan climb)
    {
        int hold = (int)Math.Round(climb.HoldS * 1000);
        (_mode, _climbStartedAt, _climbUntil) = (Mode.Climb, now, now + hold);
        _climbDashes.Clear();
        if (climb.Dash && hold >= 650)
        {
            _climbDashes.Enqueue(now + 130);
            if (hold - 205 >= 6200) _climbDashes.Enqueue(now + 6305);
        }
        _keys.SetClimb(run, true);
        run.Status("farmShiny.climb");
        return FarmStep.Running;
    }

    private FarmStep Climb(RunContext run, long now)
    {
        _keys.Refresh(run);
        while (_climbDashes.Count > 0 && now >= _climbDashes.Peek())
        {
            _climbDashes.Dequeue();
            run.Send(Tap("sprint", 75));
        }
        if (now < _climbUntil) return FarmStep.Running;
        _keys.SetClimb(run, false);
        if (_mountNext == Next.RecoveryClimb)
        {
            _recoveryPartyAfter = now + 400;
            _mode = Mode.Recover;
        }
        else if (_climbInFlight)
        {
            // A climb on the way does not count against the point's time limit.
            (_mode, _climbInFlight, _lastTickAt) = (Mode.Travel, false, now);
            _pointStartedAt += now - _climbStartedAt;
        }
        else
        {
            _mode = Mode.Travel;
            ResetPoint(now);
        }
        return FarmStep.Running;
    }

    private FarmStep MountFailed(RunContext run, string key)
    {
        run.Release();
        _keys.Forget();
        run.Log.Add(key);
        if (_picture is { } picture) MountFailure?.Invoke(picture);
        if (_xyz) return Failed(run, key);
        if (_mountNext == Next.RecoveryClimb)
        {
            _mode = Mode.Recover;
            return FarmStep.Running;
        }
        // Try again two seconds later. The attempt does not count against the point's time limit.
        _mountRetryAt = run.NowMs + 2000;
        _pointStartedAt += run.NowMs - _mountStartedAt;
        _mode = Mode.Travel;
        return FarmStep.Running;
    }

    // ---- Landing ----

    private void ResetLandingCheck()
    {
        _settle.Reset();
        _landingCheckAt = null;
        _landTries = 0;
    }

    private void StartLand(RunContext run, long now, Next next, int zone)
    {
        if (_xyz) EndFlight(run, now);
        (_mode, _landNext, _landZone) = (Mode.Land, next, zone);
        ResetLandingCheck();
        _keys.Stop(run);
        _script.Clear();
        // Nearby nameplates can start landing before the waypoint's arrival test runs.
        if (next == Next.FightHere || zone >= 0)
        {
            run.Release();
            _landingScan = _approach ?? new LandingScan(_scanSwitchAt, now, _party.Length);
            _approach = null;
            _notFlyingStreak = 0;
            run.Status("farmShiny.landingScan");
            return;
        }
        FirstSlot(now, 100);
        // Everything else that is still down goes up before the mount is released.
        _script.Add(new(InputKind.ReleaseAll), 50);
    }

    private FarmStep? ApproachStop(RunContext run, WorldPoint target, double arrival, bool reached)
    {
        if (_approach == null && _verticalAt != 0 && !_keys.Forward) return null;
        long now = run.NowMs;
        if (_approach == null && (reached || (!_brakedShort && _keys.Forward && _hasVelocity &&
            LandingScan.Approaching(_here, target, _velocity, now - _lastFixAt, arrival))))
        {
            _keys.Stop(run);
            _approach = new LandingScan(_scanSwitchAt, now, _party.Length);
            run.Log.Add("farmShiny.landingScan", $"release distance={_here.DistanceTo(target):F2} age={now - _lastFixAt}ms");
        }
        if (_approach is { } approach)
        {
            if (!approach.Settled)
            {
                _stuck.Pause(now / 1000d);
                if (BrakeAndSettle(run, approach, now) is { } waiting) return waiting;
            }
            if (!reached)
            {
                _approach = null;
                _brakedShort = true;
                run.Log.Add("farmShiny.landingScan", $"reapproach distance={_here.DistanceTo(target):F2}");
            }
        }
        return null;
    }

    private FarmStep? BrakeAndSettle(RunContext run, LandingScan scan, long now)
    {
        if (scan.TakeBrake(now))
        {
            run.Send(Tap("forward", LandingScan.BrakeMs));
            run.Log.Add("farmShiny.landingScan", "brake");
            return FarmStep.Running;
        }
        if (FreshFix(now, 0)) scan.ObserveStop(_here, _lastFixAt);
        if (scan.Settled)
        {
            run.Log.Add("farmShiny.landingScan", $"settled distance={_here.DistanceTo(_points[_index].Position):F2}");
            return null;
        }
        if (!scan.TimedOut(now)) return FarmStep.Running;
        run.Release();
        run.Log.Add("farmShiny.reviewHud", "brake");
        return FarmStep.Review;
    }

    private FarmStep Land(RunContext run, long now, Vision.Scene scene, long capturedMs)
    {
        if (BlocksParty(capturedMs)) return FarmStep.Running;
        // Step has already checked this fresh frame for a special before any switch or dismount.
        if (_landingScan is { } scan)
        {
            if (_flying)
            {
                _notFlyingStreak = 0;
                if (!scan.Settled && BrakeAndSettle(run, scan, run.NowMs) is { } waiting) return waiting;
                if (scan.NextSlot(now) is { } slot)
                {
                    run.Send(Slot(slot));
                    run.Log.Add("farmShiny.landingScan", (slot + 1).ToString());
                    _scanSwitchAt = now;
                    _slotTwo = slot != 0;
                }
                if (!scan.Complete(now)) return FarmStep.Running;
            }
            else if (now - _scanSwitchAt < 1500 || ++_notFlyingStreak < 4) return FarmStep.Running;
            _landingScan = null;
            run.Status("farmShiny.landing");
            if (!_flying && _slotTwo) FirstSlot(now, 100);
            _script.Add(new(InputKind.ReleaseAll), 50);
        }
        if (_script.Tick(now, run)) return FarmStep.Running;
        _landingCheckAt ??= now;
        bool worldVisible = scene.Page == "ap.world" && scene.Overlay == null && scene.MiniMap != null;
        if (!worldVisible)
            _settle.Reset();
        else if (_settle.Ready(capturedMs, scene.Mounted))
        {
            _airborne = false;
            if (_landNext == Next.FightHere)
            {
                _landed = true;
                StartFight(run, now, _points[_index].Position, null, false, _settle.Since);
            }
            else StartFight(run, now, _landZone >= 0 ? _points[_landZone].Position : _here, null, true, _settle.Since);
            return FarmStep.Running;
        }
        if (now - _landingCheckAt >= 6000)
        {
            run.Release();
            run.Log.Add("farmShiny.reviewHud", "landing");
            return FarmStep.Review;
        }
        // Never treat an exhausted dismount retry budget as evidence of landing.
        if (!worldVisible || !scene.Mounted || _landTries >= 3)
            return FarmStep.Running;
        if (_landTries > 0 && now - _landAt < 650) return FarmStep.Running;
        _landTries++;
        run.Send(Tap("mount", 55));
        _landAt = now + 55;
        _script.Wait(110);
        return FarmStep.Running;
    }

    /// <summary>Returns to the first party slot before landing, waiting out the limit between slot switches.</summary>
    private void FirstSlot(long now, int settleMs)
    {
        int limit = _slotTwo ? (int)Math.Max(0, 1200 - (now - _scanSwitchAt)) : 0;
        if (_recoveryPartyAfter > now) limit = Math.Max(limit, (int)(_recoveryPartyAfter - now));
        if (limit > 0) _script.Wait(limit);
        _script.Add(Slot(0), settleMs);
        _slotTwo = false;
        _scanSwitchAt = now + limit;
    }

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
}
