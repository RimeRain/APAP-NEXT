using Apap.Core;

namespace Apap.Games.AzurPromilia.Farm;

public sealed partial class FarmEngine
{
    private enum Stage { Round, Scan, Confirm, Centre, SecondCentre, Lock, Loop, Search, Depart }
    private readonly LockSearch _search = new();

    /// <summary>How one fight at a spot ended.</summary>
    private enum Exit { Cleared, NoTarget, Leashed, TimedOut, LostTarget }

    private Stage _fight;
    private WorldPoint _origin;
    private bool _onTheWay;
    private bool _inCombat, _combatHandled;
    /// <summary>A target already in view when the fight starts, before any scanning.</summary>
    private Target? _pending;
    private Target? _idleReference;
    private bool _startedInCombo, _everSawCombo, _confirmed;
    private int _round, _clearedRounds, _failedEngages, _hpFrames, _scanStep, _lockedStreak, _confirmTries;
    private int _absentTicks, _leashStreak;
    private bool _unlockedOnce, _hasScanYaw;
    private double _turned, _scanYaw;
    private const int DecisionMs = 115;
    private long _spotStartedAt, _fightStartedAt, _phaseAt, _loopAt;
    private long? _absentSince;
    private SkillReadiness _skills;
    private long _encounterAt;
    private long _gapCloseAt, _skillCastAt, _lastRAt, _lastEAt;

    // A continuous HUD signal gets one search. Only the combat loop can confirm a kill.
    private bool InterceptCombat(RunContext run, Vision.Scene scene, long now)
    {
        if (!_inCombat) { _combatHandled = false; return false; }
        if (_mode is Mode.Fight or Mode.Land) _combatHandled = true;
        if (_combatHandled || _mode == Mode.Origin || now < _combatCooldownUntil) return false;
        _combatHandled = true;
        run.Release();
        _script.Clear();
        _keys.Forget();
        FinishRecoveryClimb(now);
        _remount = _climbInFlight = false;
        _cruiseClimbMs = _aggroStreak = _earlyStreak = 0;
        _landZone = _located ? FarmPath.NearestCombatZone(_points, _index, _here, _settings.EarlyEngageRadiusM) : -1;
        run.Status("farmShiny.aggro");
        if (_airborne || scene.Mounted) StartLand(run, now, Next.FightOnTheWay, _landZone);
        else
        {
            if (_xyz) EndFlight(run, now);
            StartFight(run, now, _landZone >= 0 ? _points[_landZone].Position : _here,
                _mode == Mode.Travel ? _bar : null, true);
        }
        return true;
    }

    /// <summary>Clears one spot. A fight met on the way to a point may begin with a target in view.</summary>
    private void StartFight(RunContext run, long now, WorldPoint origin, Target? target, bool onTheWay, long? landingAt = null)
    {
        // On foot the forward and sprint keys may still be leased from approaching the spot.
        _keys.Stop(run);
        (_mode, _origin, _pending, _onTheWay) = (Mode.Fight, origin, target, onTheWay);
        (_round, _clearedRounds, _failedEngages) = (0, 0, 0);
        (_spotStartedAt, _fight) = (now, Stage.Round);
        // A pre-landing observation is stale. Only a ground encounter can supply a live target.
        if (target is null)
        {
            _search.Start(opening: true, landingAt: landingAt);
            _fight = Stage.Search;
        }
        _encounterAt = now;
        _reviewStartedAt = now;
        _combatGap.Restart();
        _skillCastAt = _lastRAt = _lastEAt = long.MinValue / 2;
        // A combat point begins on the first party slot.
        if (!onTheWay)
        {
            run.Send(Slot(0));
            _script.Wait(130);
        }
        run.Status(target is null ? "farmShiny.opening" : "farmShiny.fight");
    }

    private FarmStep Fight(RunContext run, long now)
    {
        if (_script.Tick(now, run)) return FarmStep.Running;
        return _fight switch
        {
            Stage.Round => NewRound(run, now),
            Stage.Scan => Scan(run, now),
            Stage.Confirm => Confirm(run, now),
            Stage.Centre or Stage.SecondCentre => AfterCentre(),
            Stage.Lock => Lock(run, now),
            Stage.Search => CheckLock(run, now),
            Stage.Depart => SpotDone(run, now),
            _ => CombatLoop(run, now),
        };
    }

    private FarmStep CheckLock(RunContext run, long now)
    {
        bool exhausted = _round >= _settings.MaxTargetsPerSpot ||
            now - _spotStartedAt >= (long)(_settings.SpotTotalTimeoutS * 1000);
        bool star = LockStar.Find(_vision.Frame1080!) != null;
        bool target = !exhausted && (star || _search.SawStar) && (_bar != null || Plates().Length > 0);
        bool first = star && !_search.SawStar;
        var action = _search.Observe(now, star, target, exhausted);
        if (first && !exhausted) run.Log.Add("farmShiny.residualLocked");
        switch (action)
        {
            case LockAction.Probe:
                run.Send(new(InputKind.Press, "middle", 55));
                run.Log.Add("farmShiny.residualProbe", _search.Attempts.ToString());
                break;
            case LockAction.Engage:
                _round++;
                _startedInCombo = _combo;
                run.Status("farmShiny.fight");
                return BeginLoop(run, now);
            case LockAction.UnlockThenScan:
                run.Send(new(InputKind.Press, "middle", 55));
                run.Log.Add("farmShiny.openingUnlock");
                _script.Wait(150);
                goto case LockAction.Scan;
            case LockAction.Scan:
                run.Status("farmShiny.openingScan");
                _fight = Stage.Round;
                break;
            case LockAction.Unlock:
                run.Send(new(InputKind.Press, "middle", 55));
                run.Log.Add("farmShiny.residualUnlock");
                // Let the press finish before SpotDone releases inputs or takes off.
                _script.Wait(100);
                _fight = Stage.Depart;
                break;
            case LockAction.Leave:
                run.Log.Add("farmShiny.residualLeave");
                return SpotDone(run, now);
        }
        return FarmStep.Running;
    }

    /// <summary>Initial acquisition and retries before the first confirmed kill.</summary>
    private FarmStep NewRound(RunContext run, long now)
    {
        if (_round >= _settings.MaxTargetsPerSpot || now - _spotStartedAt >= (long)(_settings.SpotTotalTimeoutS * 1000))
            return SpotDone(run, now);
        _round++;
        var target = _pending;
        (_pending, _startedInCombo) = (null, false);
        if (target is not null) return EngageOrLoop(run, now, target, false);
        (_scanStep, _turned, _hasScanYaw, _unlockedOnce, _lockedStreak) = (0, 0, false, false, 0);
        _fight = Stage.Scan;
        return FarmStep.Running;
    }

    /// <summary>Twelve steps of 60 degrees. The camera turns until a target shows or a full circle is covered.</summary>
    private FarmStep Scan(RunContext run, long now)
    {
        if (_combo && _bar != null) return EngageOrLoop(run, now, _bar, true);
        if (_yaw is { } yaw)
        {
            if (_hasScanYaw)
            {
                double delta = Geometry.Turn(_scanYaw, yaw);
                if (delta > 0 && delta <= 135) _turned += delta;
                // A camera that did not follow two turns in a row is locked: one middle click frees it.
                _lockedStreak = !_unlockedOnce && Math.Abs(delta) < 5 ? _lockedStreak + 1 : 0;
                if (_lockedStreak >= 2 && _vision.Frame1080 is { } view && LockStar.Find(view) != null)
                {
                    (_lockedStreak, _unlockedOnce) = (0, true);
                    run.Send(new(InputKind.Press, "middle", 55));
                    _script.Wait(90);
                }
            }
            (_scanYaw, _hasScanYaw) = (yaw, true);
        }
        if (_script.Busy) return FarmStep.Running;
        Target[] plates = Plates();
        var idle = plates.Length > 0 ? plates[0] : (Target?)null;
        // A large, clear nameplate is engaged at once. Anything weaker is re-checked on a later frame.
        if (idle is { Score: >= 0.72, Scale: >= 0.68 }) return EngageOrLoop(run, now, idle, false);
        if (_bar is not null || idle is not null)
        {
            (_idleReference, _confirmTries, _phaseAt, _fight) = (idle, 0, now + 65, Stage.Confirm);
            return FarmStep.Running;
        }
        return TurnOrFinish(run, now);
    }

    private FarmStep Confirm(RunContext run, long now)
    {
        if (now < _phaseAt) return FarmStep.Running;
        Target[] plates = Plates();
        var again = _bar is { } bar ? bar : plates.Length > 0 ? plates[0] : (Target?)null;
        // The second hit counts when the combo counter shows, or when it lies near the first one.
        bool near = again is { } second && (_idleReference is not { } first ||
            Math.Abs(second.CenterX - first.CenterX) <= 380 && Math.Abs(second.CenterY - first.CenterY) <= 210);
        if (_combo && again != null) return EngageOrLoop(run, now, again, true);
        if (near && again is not null) return EngageOrLoop(run, now, again, false);
        if (++_confirmTries < 2)
        {
            _phaseAt = now + 65;
            return FarmStep.Running;
        }
        _fight = Stage.Scan;
        return TurnOrFinish(run, now);
    }

    /// <summary>Turns to the next step, or ends the scan once a full circle or all twelve steps are used up.</summary>
    private FarmStep TurnOrFinish(RunContext run, long now)
    {
        // Six turns cover a full circle. The twelfth step is the last either way.
        if (_scanStep >= 5 && _turned >= 360 || _scanStep >= 11) return SpotDone(run, now);
        _scanStep++;
        // 60 degrees, sent as six smaller moves so the camera keeps up.
        int step = (int)Math.Round(Math.Clamp(60 * _calibration.PixelsPerDegree, 360, 1400));
        for (int i = 0; i < 6; i++)
            _script.Add(new(InputKind.Turn, Value: step / 6 + (i == 5 ? step - step / 6 * 6 : 0)), i < 5 ? 8 : 115);
        return FarmStep.Running;
    }

    private FarmStep EngageOrLoop(RunContext run, long now, Target? target, bool inCombo)
    {
        _startedInCombo = inCombo;
        // Every nameplate scale is at or above the closeness threshold, so a target never has to be walked up to.
        if (inCombo || target is null) return BeginLoop(run, now);
        return Centre(target.Value.CenterX, Stage.Centre);
    }

    /// <summary>Turns the camera towards a screen column. Corrections under 14 px are skipped.</summary>
    private FarmStep Centre(double columnX, Stage next)
    {
        _fight = next;
        int dx = Math.Clamp((int)Math.Round((columnX - 960) * 0.042 * _calibration.PixelsPerDegree), -280, 280);
        if (Math.Abs(dx) <= 14) return FarmStep.Running;
        for (int i = 0; i < 4; i++) _script.Add(new(InputKind.Turn, Value: dx / 4 + (i == 3 ? dx - dx / 4 * 4 : 0)), 7);
        _script.Wait(40);
        return FarmStep.Running;
    }

    private FarmStep AfterCentre()
    {
        // A second correction needs a new observation, not the offset before the first turn.
        if (_fight == Stage.Centre && (_bar ?? Plates().FirstOrDefault()) is { CenterX: > 0 } current &&
            Math.Abs(current.CenterX - 960) > 95) return Centre(current.CenterX, Stage.SecondCentre);
        _fight = Stage.Lock;
        return FarmStep.Running;
    }

    private FarmStep Lock(RunContext run, long now)
    {
        if (_combo && _bar != null) return EngageOrLoop(run, now, _bar, true);
        if (_vision.Frame1080 is { } view && LockStar.Find(view) != null) return BeginLoop(run, now);
        run.Send(new(InputKind.Press, "middle", 55));
        _script.Wait(75);
        return BeginLoop(run, now + 75);
    }

    private FarmStep BeginLoop(RunContext run, long now)
    {
        _fight = Stage.Loop;
        (_fightStartedAt, _loopAt) = (now, 0);
        (_everSawCombo, _confirmed) = (_startedInCombo, _startedInCombo);
        _hpFrames = _absentTicks = _leashStreak = 0;
        _absentSince = null;
        _gapCloseAt = now;
        return FarmStep.Running;
    }

    /// <summary>The fight itself, one decision per 115 ms: a skill when one is ready, attacks in between.</summary>
    private FarmStep CombatLoop(RunContext run, long now)
    {
        if (now - _loopAt < DecisionMs) return FarmStep.Running;
        _loopAt = now;
        // The whole spot has a time budget. A target that never fought back has a shorter one.
        bool budget = now - _spotStartedAt >= (long)(_settings.EngagementLimitS * 1000);
        if (budget || !_everSawCombo && now - _fightStartedAt >= (long)(_settings.SingleTargetTimeoutS * 1000))
        {
            run.Log.Add("farmShiny.combatTimeout", $"spot={now - _spotStartedAt}ms target={now - _fightStartedAt}ms");
            return LeaveFight(run, Exit.TimedOut);
        }
        bool recentR = now - _lastRAt <= 4500;
        // The minimap can return before the target bar and combo counter. Absence during
        // this window is not evidence of a kill, even when positioning already works.
        if (recentR && _bar is null)
        {
            (_absentTicks, _absentSince, _leashStreak) = (0, null, 0);
            return FarmStep.Running;
        }
        // Three frames outside the leash without fighting: the target is given up.
        bool outside = !recentR && !_combo && _located && _here.DistanceTo(_origin) > _settings.MaxLeashM;
        _leashStreak = outside ? _leashStreak + 1 : 0;
        if (_leashStreak >= 3)
        {
            run.Status("farmShiny.leashed");
            return LeaveFight(run, Exit.Leashed);
        }
        if (_combo)
        {
            (_everSawCombo, _confirmed) = (true, true);
        }
        _hpFrames = _bar is null ? 0 : _hpFrames + 1;
        if (_hpFrames >= 3) _confirmed = true;
        if (_confirmed)
        {
            if (_bar == null)
            {
                _absentSince ??= now;
                _absentTicks++;
            }
            switch (FarmGuard.Target(_bar != null, _combo || _inCombat, _absentTicks, now - (_absentSince ?? now)))
            {
                case TargetState.Rescan:
                    run.Log.Add("farmShiny.disengaged");
                    run.Status("farmShiny.disengaged");
                    return LeaveFight(run, Exit.LostTarget);
                case TargetState.Clear:
                    run.Status("farmShiny.roundDone");
                    return LeaveFight(run, _everSawCombo ? Exit.Cleared : Exit.NoTarget);
                case TargetState.Wait: return FarmStep.Running;
            }
            _absentTicks = 0;
            _absentSince = null;
            if (!_everSawCombo && now - _fightStartedAt >= 3000)
            {
                run.Status("farmShiny.noHit");
                return LeaveFight(run, Exit.NoTarget);
            }
            double row = _bar is { } low ? low.CenterY : 9999;
            int width = _bar is { } narrow ? narrow.Width : 999;
            // Keep the combo and distant-target pulses, but never chase a missing bar.
            if ((_combo || row < 400 && width < 70) && now - _gapCloseAt >= 1800)
            {
                run.Send(Hold("forward", 280));
                _gapCloseAt = now;
            }
            bool skillFree = now - _skillCastAt >= 650;
            if (skillFree && FarmGuard.Cast(_skills.R, now - _lastRAt, 8000))
            {
                run.Log.Add("farmShiny.requestR");
                run.Send(Tap("skillR", 55));
                (_skillCastAt, _lastRAt) = (now, now);
            }
            else if (skillFree && FarmGuard.Cast(_skills.E, now - _lastEAt, 4500))
            {
                run.Send(Tap("skillE", 55));
                (_skillCastAt, _lastEAt) = (now, now);
            }
            else run.Send(new(InputKind.Press, "", 45));
        }
        else
        {
            // Nothing confirmed the fight yet: keep attacking, but not for more than five seconds.
            if (now - _fightStartedAt >= 5000)
            {
                if (_clearedRounds == 0 && _vision.Frame1080 is { } view && LockStar.Find(view) != null)
                    run.Send(new(InputKind.Press, "middle", 55));
                return LeaveFight(run, Exit.NoTarget);
            }
            if (now - _skillCastAt >= 650 && FarmGuard.Cast(_skills.E, now - _lastEAt, 4500))
            {
                run.Send(Tap("skillE", 55));
                (_skillCastAt, _lastEAt) = (now, now);
            }
            else run.Send(new(InputKind.Press, "", 45));
        }
        return FarmStep.Running;
    }

    private FarmStep LeaveFight(RunContext run, Exit exit)
    {
        run.Release();
        _keys.Forget();
        if (exit == Exit.Cleared || _clearedRounds > 0 && exit is Exit.NoTarget or Exit.LostTarget)
        {
            if (exit == Exit.Cleared) _clearedRounds++;
            _search.Start();
            _fight = Stage.Search;
            _script.Wait(170);
            run.Status("farmShiny.residual");
            return FarmStep.Running;
        }
        switch (exit)
        {
            case Exit.LostTarget:
                _script.Wait(100);
                break;
            case Exit.NoTarget:
                // One more look is allowed after nothing was found twice in a row at most.
                if (++_failedEngages >= 2) return SpotDone(run, run.NowMs);
                _script.Wait(100);
                break;
            default:
                return SpotDone(run, run.NowMs);
        }
        _fight = Stage.Round;
        return FarmStep.Running;
    }

    private FarmStep SpotDone(RunContext run, long now)
    {
        if (_onTheWay) return BackToLine(run, now);
        if (_clearedRounds > 0)
        {
            SpotsCleared++;
            run.Log.Add("farmShiny.spotCleared", _clearedRounds.ToString());
            SpotCleared?.Invoke(_points[_index].Position);
        }
        else
        {
            SpotsSkipped++;
            run.Log.Add("farmShiny.spotEmpty");
        }
        _cleared.Add(_index);
        _combatCooldownUntil = now + 500;
        ResetSteering();
        // The next point is flown to: on the ground, the travel mounts again by itself.
        _mode = Mode.Travel;
        return Advance(run, now);
    }

    private FarmStep BackToLine(RunContext run, long now)
    {
        _pointStartedAt += now - _encounterAt;
        _combatCooldownUntil = now + 500;
        _stuck.Reset();
        ResetSteering();
        // A spot cleared from a distance counts as done when the fight stayed within 8 m of it.
        if (_landZone >= 0 && _clearedRounds > 0 && _lastHere is { } here)
        {
            double off = here.DistanceTo(_points[_landZone].Position);
            if (off <= 8)
            {
                _cleared.Add(_landZone);
                SpotCleared?.Invoke(_points[_landZone].Position);
            }
            if (off <= 14 && _points[_landZone].HeightM is { } fought) _lastHeight = fought;
        }
        int passed = FarmPath.AdvancePassed(_points, _index, _here, _cleared);
        if (passed > _index)
        {
            // The height is taken to be that of the last point with a recorded height that was skipped over.
            for (int k = passed - 1; k >= _index; k--)
                if (_points[k].HeightM is { } skipped)
                {
                    _lastHeight = skipped;
                    break;
                }
            _index = passed;
            ResetPoint(now);
        }
        _mode = Mode.Travel;
        return FarmStep.Running;
    }
}
