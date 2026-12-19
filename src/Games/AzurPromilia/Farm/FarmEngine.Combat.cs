using Apap.Core;

namespace Apap.Games.AzurPromilia.Farm;

public sealed partial class FarmEngine
{
    private enum Stage { Round, Scan, Confirm, Centre, SecondCentre, Lock, Loop }

    /// <summary>How one fight at a spot ended.</summary>
    private enum Exit { Cleared, NoTarget, Leashed, TimedOut }

    private Stage _fight;
    private WorldPoint _origin;
    private bool _onTheWay;
    /// <summary>A target already in view when the fight starts, before any scanning.</summary>
    private Target? _pending;
    private Target? _idleReference;
    private bool _startedInCombo, _everSawCombo, _confirmed;
    private int _round, _clearedRounds, _failedEngages, _hpFrames, _scanStep, _lockedStreak, _confirmTries;
    private int _shifts;
    private int _absentTicks, _leashStreak;
    private bool _unlockedOnce, _hasScanYaw;
    private double _turned, _scanYaw, _engagedX;
    private long _spotStartedAt, _fightStartedAt, _phaseAt, _loopAt;
    private long? _lastHitAt, _absentSince, _cutsceneSince;
    private long _gapCloseAt, _skillCastAt, _lastRAt, _lastEAt;

    /// <summary>Clears one spot. A fight met on the way to a point may begin with a target in view.</summary>
    private void StartFight(RunContext run, long now, WorldPoint origin, Target? target, bool onTheWay)
    {
        // On foot the forward and sprint keys may still be leased from approaching the spot.
        _keys.Stop(run);
        (_mode, _origin, _pending, _onTheWay) = (Mode.Fight, origin, target, onTheWay);
        (_round, _clearedRounds, _failedEngages) = (0, 0, 0);
        _shifts = 0;
        (_spotStartedAt, _fight) = (now, Stage.Round);
        // A combat point begins on the first party slot.
        if (!onTheWay)
        {
            run.Send(Slot(0));
            _script.Wait(130);
        }
        run.Status("farmShiny.fight");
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
            _ => CombatLoop(run, now),
        };
    }

    /// <summary>Up to five targets per spot. Each is found by a scan unless one is already pending.</summary>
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
        if (!_located) return TurnOrFinish(run, now, true);
        if (_yaw is { } yaw)
        {
            if (_hasScanYaw)
            {
                double delta = Geometry.Turn(_scanYaw, yaw);
                if (delta > 0 && delta <= 135) _turned += delta;
                // A camera that did not follow two turns in a row is locked: one middle click frees it.
                _lockedStreak = !_unlockedOnce && Math.Abs(delta) < 5 ? _lockedStreak + 1 : 0;
                if (_lockedStreak >= 2)
                {
                    (_lockedStreak, _unlockedOnce) = (0, true);
                    run.Send(new(InputKind.Press, "middle", 55));
                    _script.Wait(90);
                }
            }
            (_scanYaw, _hasScanYaw) = (yaw, true);
        }
        if (_script.Busy) return FarmStep.Running;
        if (_combo) return EngageOrLoop(run, now, _bar, true);
        Target[] plates = Plates();
        var idle = plates.Length > 0 ? plates[0] : (Target?)null;
        // A large, clear nameplate is engaged at once. Anything weaker is re-checked on a later frame.
        if (idle is { Score: >= 0.72, Scale: >= 0.68 }) return EngageOrLoop(run, now, idle, false);
        if (_bar is not null || idle is not null)
        {
            (_idleReference, _confirmTries, _phaseAt, _fight) = (idle, 0, now + 65, Stage.Confirm);
            return FarmStep.Running;
        }
        return TurnOrFinish(run, now, false);
    }

    private FarmStep Confirm(RunContext run, long now)
    {
        if (now < _phaseAt) return FarmStep.Running;
        Target[] plates = Plates();
        var again = _bar is { } bar ? bar : plates.Length > 0 ? plates[0] : (Target?)null;
        // The second hit counts when the combo counter shows, or when it lies near the first one.
        bool near = again is { } second && (_idleReference is not { } first ||
            Math.Abs(second.CenterX - first.CenterX) <= 380 && Math.Abs(second.CenterY - first.CenterY) <= 210);
        if (_combo) return EngageOrLoop(run, now, again, true);
        if (near && again is not null) return EngageOrLoop(run, now, again, false);
        if (++_confirmTries < 2)
        {
            _phaseAt = now + 65;
            return FarmStep.Running;
        }
        return TurnOrFinish(run, now, false);
    }

    /// <summary>Turns to the next step, or ends the scan once a full circle or all twelve steps are used up.</summary>
    private FarmStep TurnOrFinish(RunContext run, long now, bool blind)
    {
        // Without a position the camera is not turned: the step is only waited out.
        if (blind)
        {
            _script.Wait(110);
            return ++_scanStep >= 12 ? ScanEnded(run, now) : FarmStep.Running;
        }
        // Six turns cover a full circle. The twelfth step is the last either way.
        if (_scanStep >= 5 && _turned >= 360 || _scanStep >= 11) return ScanEnded(run, now);
        _scanStep++;
        // 60 degrees, sent as six smaller moves so the camera keeps up.
        int step = (int)Math.Round(Math.Clamp(60 * _calibration.PixelsPerDegree, 360, 1400));
        for (int i = 0; i < 6; i++)
            _script.Add(new(InputKind.Turn, Value: step / 6 + (i == 5 ? step - step / 6 * 6 : 0)), i < 5 ? 8 : 115);
        return FarmStep.Running;
    }

    /// <summary>
    /// A full turn showed nothing. Before the spot is given up, the party steps aside and looks once more:
    /// a trunk or a rock between the camera and the mobs hides a spot that is not empty. Two steps aside
    /// at most, each towards a different side, and each far enough to clear what stood in the way.
    /// </summary>
    private const int ShiftSteps = 2, ShiftMs = 420;
    private static readonly string[] ShiftKeys = ["backward", "right"];

    private FarmStep ScanEnded(RunContext run, long now)
    {
        if (_shifts >= ShiftSteps || _onTheWay || now - _spotStartedAt >= (long)(_settings.SpotTotalTimeoutS * 1000))
            return SpotDone(run, now);
        // The first step back, the second sideways: whatever blocked the view is left behind.
        run.Send(Hold(ShiftKeys[_shifts], ShiftMs));
        _script.Wait(ShiftMs + 120);
        _shifts++;
        (_scanStep, _turned, _hasScanYaw, _unlockedOnce, _lockedStreak) = (0, 0, false, false, 0);
        run.Status("farmShiny.shiftScan");
        return FarmStep.Running;
    }

    private FarmStep EngageOrLoop(RunContext run, long now, Target? target, bool inCombo)
    {
        _startedInCombo = inCombo;
        // Every nameplate scale is at or above the closeness threshold, so a target never has to be walked up to.
        if (inCombo || target is null) return BeginLoop(run, now);
        _engagedX = target.Value.CenterX;
        return Centre(_engagedX, Stage.Centre);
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
        // A target still far from the centre is centred once more before it is locked.
        if (_fight == Stage.Centre && Math.Abs(_engagedX - 960) > 95) return Centre(_engagedX, Stage.SecondCentre);
        _fight = Stage.Lock;
        return FarmStep.Running;
    }

    private FarmStep Lock(RunContext run, long now)
    {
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
        _lastHitAt = _startedInCombo ? now : null;
        (_absentSince, _cutsceneSince) = (null, null);
        _gapCloseAt = now;
        _skillCastAt = _lastRAt = _lastEAt = long.MinValue / 2;
        return FarmStep.Running;
    }

    /// <summary>The fight itself, one decision per 115 ms: a skill when one is ready, attacks in between.</summary>
    private FarmStep CombatLoop(RunContext run, long now)
    {
        if (now - _loopAt < 115) return FarmStep.Running;
        _loopAt = now;
        // The whole spot has a time budget. A target that never fought back has a shorter one.
        bool budget = now - _spotStartedAt >= (long)(Math.Max(_settings.SpotTotalTimeoutS, 75) * 1000);
        if (budget || !_everSawCombo && now - _fightStartedAt >= (long)(_settings.SingleTargetTimeoutS * 1000))
            return LeaveFight(run, Exit.TimedOut);
        bool recentR = now - _lastRAt <= 4500;
        // The minimap can return before the target bar and combo counter. Absence during
        // this window is not evidence of a kill, even when positioning already works.
        if (recentR && !_combo && _bar is null)
        {
            (_absentTicks, _absentSince, _leashStreak) = (0, null, 0);
            return FarmStep.Running;
        }
        // An ultimate hides the minimap. A confirmed fight tolerates that for a few seconds.
        if (_confirmed && !_located)
        {
            _cutsceneSince ??= now;
            if (now - _cutsceneSince <= (recentR ? 4500 : 2800))
            {
                (_absentTicks, _absentSince, _leashStreak) = (0, null, 0);
                _loopAt = now + 5;
                return FarmStep.Running;
            }
        }
        else _cutsceneSince = null;
        // Three frames outside the leash without fighting: the target is given up.
        bool outside = !recentR && !_combo && _located && _here.DistanceTo(_origin) > _settings.MaxLeashM;
        _leashStreak = outside ? _leashStreak + 1 : 0;
        if (_leashStreak >= 3)
        {
            run.Status("farmShiny.leashed");
            return LeaveFight(run, Exit.Leashed);
        }
        var picture = _vision.Frame1080;
        var skills = picture is null ? new SkillReadiness(null, null, null) : SkillIcons.Read(picture);
        if (_combo)
        {
            if (!_everSawCombo) _lastHitAt = now;
            (_everSawCombo, _confirmed) = (true, true);
        }
        _hpFrames = _bar is null ? 0 : _hpFrames + 1;
        if (_hpFrames >= 3) _confirmed = true;
        if (_combo || _confirmed && _bar is not null)
        {
            _absentTicks = 0;
            _absentSince = null;
            long sinceHit = _lastHitAt is { } hit ? now - hit : now - _fightStartedAt;
            if (!_everSawCombo && now - _fightStartedAt >= 3000)
            {
                run.Status("farmShiny.noHit");
                return LeaveFight(run, Exit.NoTarget);
            }
            if (_combo && _bar is null && sinceHit >= 6000)
            {
                run.Status("farmShiny.disengaged");
                return LeaveFight(run, Exit.TimedOut);
            }
            double row = _bar is { } low ? low.CenterY : 9999;
            int width = _bar is { } narrow ? narrow.Width : 999;
            // No hit for a while: step closer to the target.
            if ((_combo && sinceHit >= 1800 || _bar is not null && row < 400 && width < 70 && sinceHit >= 1400) &&
                now - _gapCloseAt >= 1800)
            {
                run.Send(Hold("forward", 280));
                _gapCloseAt = now;
            }
            bool skillFree = now - _skillCastAt >= 650;
            if (skillFree && (skills.R != false || now - _lastRAt >= 8000))
            {
                run.Log.Add("farmShiny.requestR");
                run.Send(Tap("skillR", 55));
                (_skillCastAt, _lastRAt) = (now, now);
            }
            else if (skillFree && (skills.E != false || now - _lastEAt >= 4500))
            {
                run.Send(Tap("skillE", 55));
                (_skillCastAt, _lastEAt) = (now, now);
            }
            else run.Send(new(InputKind.Press, "", 45));
        }
        else if (!_confirmed)
        {
            // Nothing confirmed the fight yet: keep attacking, but not for more than five seconds.
            if (now - _fightStartedAt >= 5000)
            {
                run.Send(new(InputKind.Press, "middle", 55));
                return LeaveFight(run, Exit.NoTarget);
            }
            if (now - _lastEAt >= 4500)
            {
                run.Send(Tap("skillE", 55));
                (_skillCastAt, _lastEAt) = (now, now);
            }
            else run.Send(new(InputKind.Press, "", 45));
        }
        else
        {
            // Both the counter and the bars are gone: after a few frames the round is over.
            _absentSince ??= now;
            _absentTicks++;
            if (_absentTicks >= (_everSawCombo ? 3 : 4) && now - _absentSince >= (_everSawCombo ? 380 : 550))
            {
                run.Status("farmShiny.roundDone");
                return LeaveFight(run, _everSawCombo ? Exit.Cleared : Exit.NoTarget);
            }
        }
        return FarmStep.Running;
    }

    private FarmStep LeaveFight(RunContext run, Exit exit)
    {
        run.Release();
        _keys.Forget();
        switch (exit)
        {
            case Exit.Cleared:
                // A cleared target is followed by a new look around.
                (_clearedRounds, _failedEngages) = (_clearedRounds + 1, 0);
                _script.Wait(170);
                break;
            case Exit.NoTarget:
                // One more look is allowed after nothing was found twice in a row at most.
                if (++_failedEngages >= 2) return SpotDone(run, run.NowMs);
                _script.Wait(100);
                break;
            default:
                // A fight that ran out of the leash or of time still counts as a cleared target.
                if (_startedInCombo) _clearedRounds++;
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
