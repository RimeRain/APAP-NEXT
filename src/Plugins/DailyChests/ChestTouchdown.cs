using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Plugins.DailyChests;

public sealed partial class ChestHandoffController
{
    private enum TouchdownPhase { None, Descending, ConfirmLanded, Ascending }

    private TouchdownPhase _touchdownPhase;
    private double _pendingTouchdownFloorZ, _touchdownAscendBaseZ, _touchdownAscendTotalMeters;
    private long _touchdownStartMs, _touchdownHoldEndMs, _touchdownLandedSince;
    private long _touchdownAscendStartMs, _touchdownAscendEndMs, _touchdownRelaunchWaitSince;
    private bool _touchdownWasGrounded, _touchdownRelaunchRetried;
    private double? _touchdownSawHeading;
    private readonly ChestSweepWindow _ascendWindow = new();

    private void ResetTouchdownState()
    {
        _touchdownPhase = TouchdownPhase.None;
        _pendingTouchdownFloorZ = _touchdownAscendBaseZ = _touchdownAscendTotalMeters = 0;
        _touchdownStartMs = _touchdownHoldEndMs = _touchdownLandedSince = 0;
        _touchdownAscendStartMs = _touchdownAscendEndMs = _touchdownRelaunchWaitSince = 0;
        _touchdownWasGrounded = _touchdownRelaunchRetried = false;
        _touchdownSawHeading = null;
        _ascendWindow.Reset();
    }

    private double? ResolveTouchdownFloorZ()
    {
        if (_segment.WalkApproach != null || _segment.TouchdownResetsByWaypointIndex != null ||
            _spec.ViewpointAltitudeAboveChestMeters < 0)
            return null;
        if (_game.NavMesh != null)
            return ChestFlightMath.ResolveSafeTouchdownFloorZ(_atlas, _game.NavMesh, _spec.ViewpointPosition, TargetZ, _options);
        return _options.BakedTouchdownFloorZ?.Invoke(_spec.ChestId);
    }

    private HandoffStepResult? TryStartEmptyTouchdown(RunContext run, Scene scene)
    {
        if (_touchdownCalibrated || !scene.Flying) return null;
        if (_position.DistanceTo(_spec.ViewpointPosition) > 2.5) return null;
        if (ResolveTouchdownFloorZ() is not { } floorZ) return null;

        long now = run.NowMs;
        int holdMs = _game.StationaryAdjustment(now, -_options.EmptyTouchdownDepthMeters, _options.EmptyTouchdownMaxHoldMs).Milliseconds;
        if (holdMs <= 0)
            holdMs = ChestFlightMath.TouchdownHoldMs(_options.EmptyTouchdownDepthMeters, EffectiveFlightSpeed(now), _options);
        if (holdMs <= 0) return null;

        _touchdownCalibrated = true;
        _pendingTouchdownFloorZ = floorZ;
        _touchdownPhase = TouchdownPhase.Descending;
        _touchdownStartMs = now;
        _touchdownHoldEndMs = now + holdMs;
        _touchdownLandedSince = 0;
        _touchdownSawHeading = null;
        _ascendWindow.Reset();
        ClearWait();

        double? speed = EffectiveFlightSpeed(now);
        string spd = speed is { } s ? $"{s:F0}" : "900";
        run.Log.Add("dailyChests.touchdown",
            $"{_spec.ChestId} start floorZ={floorZ:F2} targetZ={TargetZ:F2} depth={_options.EmptyTouchdownDepthMeters:F1}m speed={spd} hold={holdMs}ms");
        run.Send(new(InputKind.Hold, _game.Settings.Bindings["descend"], holdMs));
        _ready = now + Math.Min(150, holdMs);
        return Pending;
    }

    // Keeps YOLO active throughout touchdown descent and ascent:
    // - Descent always completes to anchor ground Z (recording any glimpsed heading).
    // - Ascent stops immediately on 2 consistent visual frames (or F prompt) and enters ApproachAndInteract.
    private async ValueTask<HandoffStepResult> AdvanceTouchdownAsync(
        Frame frame, Scene scene, RunContext run, CancellationToken cancel)
    {
        long now = run.NowMs;
        var snap = await _vision.InspectAsync(frame, scene, now, cancel).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        if (snap.FrameSequence != frame.Sequence || !_game.IsCurrent(frame))
        {
            LogWait(run, now, "touchdown_snap_mismatch", scene, snap);
            return Pending;
        }
        if (snap.MountHudVisible == false)
        {
            run.Release();
            ResetTouchdownState();
            run.Log.Add("dailyChests.touchdown", $"{_spec.ChestId} abort=dismounted_during_touchdown");
            return Exit(run, Review("touchdown_dismounted", now));
        }

        if (_touchdownPhase == TouchdownPhase.Descending)
        {
            if (snap.BestChest is { } seen &&
                (scene.CameraDeg is not { } cam || ChestFlightMath.MatchesSearchBearing(_position, Chest.ToWorld2D(), cam, seen, _options)))
                _touchdownSawHeading = scene.CameraDeg;

            if (!scene.Flying || now >= _touchdownHoldEndMs)
            {
                _touchdownPhase = TouchdownPhase.ConfirmLanded;
                _touchdownLandedSince = frame.CapturedMs;
                _ready = now + 100;
                return Pending;
            }
            _ready = Math.Min(_touchdownHoldEndMs, now + 150);
            return Pending;
        }

        if (_touchdownPhase == TouchdownPhase.ConfirmLanded)
        {
            if (snap.BestChest is { } seen &&
                (scene.CameraDeg is not { } cam || ChestFlightMath.MatchesSearchBearing(_position, Chest.ToWorld2D(), cam, seen, _options)))
                _touchdownSawHeading = scene.CameraDeg;

            long waitElapsed = now - _touchdownHoldEndMs;
            if (waitElapsed >= _options.TouchdownLimitMs + _options.EmptyTouchdownSettleMs)
            {
                run.Release();
                ResetTouchdownState();
                run.Log.Add("dailyChests.touchdown", $"{_spec.ChestId} abort=landing_unconfirmed fly={scene.Flying} mnt={snap.MountHudVisible}");
                return Exit(run, Review("touchdown_unconfirmed", now));
            }
            if (snap.MountHudVisible != true)
            {
                _ready = now + 100;
                return Pending;
            }
            bool grounded = !scene.Flying;
            bool fullPressSettled = waitElapsed >= _options.EmptyTouchdownSettleMs;
            if (!grounded && !fullPressSettled)
            {
                _ready = now + 100;
                return Pending;
            }
            if (grounded && frame.CapturedMs - _touchdownLandedSince < _options.EmptyTouchdownSettleMs)
            {
                _ready = now + 100;
                return Pending;
            }

            bool located = Locate(frame, scene, run, cancel);
            cancel.ThrowIfCancellationRequested();
            if (!_game.IsCurrent(frame)) return Pending;
            if (located && _position.DistanceTo(_spec.ViewpointPosition) > 2.5)
            {
                run.Release();
                ResetTouchdownState();
                run.Log.Add("dailyChests.touchdown",
                    $"{_spec.ChestId} abort=drifted dist={_position.DistanceTo(_spec.ViewpointPosition):F1}m");
                return Exit(run, Review("touchdown_drifted", now));
            }

            double hoverFloor = grounded ? 0.0 : _options.EmptyTouchdownHoverFloorMeters;
            _z = _pendingTouchdownFloorZ + hoverFloor;
            _returnZ = TargetZ;
            double riseDelta = TargetZ - _z;
            run.Log.Add("dailyChests.touchdown",
                $"{_spec.ChestId} confirmed floorZ={_pendingTouchdownFloorZ:F2} hover={hoverFloor:F2}m z={_z:F2} fly={scene.Flying} rise={riseDelta:F2}m");
            if (riseDelta <= _options.AltitudeToleranceMeters && scene.Flying)
                return FinishTouchdownToResweep(now, run);

            double commandDelta = Math.Max(riseDelta, 0.5);
            var (ascendMs, riseMeters) = _game.StationaryAdjustment(now, commandDelta, _options.MaxVerticalHoldMs);
            if (ascendMs <= 0)
            {
                ascendMs = Math.Abs(ChestFlightMath.VerticalHoldMs(commandDelta, _options, EffectiveFlightSpeed(now)));
                riseMeters = Math.Max(0, ChestFlightMath.AfterHold(_z, ascendMs / 1000.0, _options.Flight, EffectiveFlightSpeed(now)) - _z);
            }
            _touchdownPhase = TouchdownPhase.Ascending;
            _touchdownWasGrounded = grounded;
            _touchdownRelaunchRetried = false;
            _touchdownRelaunchWaitSince = 0;
            _touchdownAscendBaseZ = _z;
            _touchdownAscendTotalMeters = Math.Abs(riseMeters);
            _touchdownAscendStartMs = now;
            _touchdownAscendEndMs = now + ascendMs;
            _ascendWindow.Reset();
            run.Log.Add("dailyChests.touchdown",
                $"{_spec.ChestId} ascend baseZ={_z:F2} goalZ={TargetZ:F2} estRise={_touchdownAscendTotalMeters:F2}m ms={ascendMs}");
            run.Send(new(InputKind.Hold, _game.Settings.Bindings["jump"], ascendMs));
            _ready = now + Math.Min(120, ascendMs);
            return Pending;
        }

        // TouchdownPhase.Ascending
        var matchBox = snap.BestChest is { } cand &&
            (scene.CameraDeg is not { } facing || ChestFlightMath.MatchesSearchBearing(_position, Chest.ToWorld2D(), facing, cand, _options))
            ? cand : null;
        _ascendWindow.Add(matchBox, scene.CameraDeg, maxDx: 0.06, maxDy: 0.09);

        if (snap.InteractPromptVisible || _ascendWindow.ConfirmedEarly)
        {
            run.Release();
            double frac = Math.Clamp((double)(now - _touchdownAscendStartMs) /
                Math.Max(1, _touchdownAscendEndMs - _touchdownAscendStartMs), 0.0, 1.0);
            _z = _touchdownAscendBaseZ + _touchdownAscendTotalMeters * frac;
            _returnZ = TargetZ;
            if (_touchdownWasGrounded) _game.ConfirmLaunch(_touchdownAscendStartMs);
            if (_ascendWindow.Best is { } hit)
            {
                RememberChest(hit, _ascendWindow.BestHeading ?? scene.CameraDeg);
                _confirmedStamp = _lastStamp;
            }
            string hitTag = _ascendWindow.Best is { } hb ? $"{hb.Confidence:F2}@({hb.CenterX:F2},{hb.CenterY:F2})" : "prompt";
            run.Log.Add("dailyChests.touchdown",
                $"{_spec.ChestId} ascend_visual_hit={hitTag} z={_z:F2} targetZ={TargetZ:F2} frac={frac:F2}");
            ResetTouchdownState();
            ClearWait();
            _stage = HandoffStage.ApproachAndInteract;
            _ready = now + 180;
            return Pending;
        }

        if (now < _touchdownAscendEndMs)
        {
            _ready = Math.Min(_touchdownAscendEndMs, now + 120);
            return Pending;
        }

        if (!scene.Flying)
        {
            if (_touchdownRelaunchWaitSince == 0) _touchdownRelaunchWaitSince = now;
            if (now - _touchdownRelaunchWaitSince < _options.FlightConfirmMs)
            {
                _ready = now + 100;
                return Pending;
            }
            if (!_touchdownRelaunchRetried)
            {
                _touchdownRelaunchRetried = true;
                _touchdownRelaunchWaitSince = 0;
                int retryMs = _options.JumpHoldMs;
                _touchdownAscendStartMs = now;
                _touchdownAscendEndMs = now + retryMs;
                run.Log.Add("dailyChests.touchdown", $"{_spec.ChestId} relaunch_retry ms={retryMs}");
                run.Send(new(InputKind.Hold, _game.Settings.Bindings["jump"], retryMs));
                _ready = now + Math.Min(120, retryMs);
                return Pending;
            }
            run.Release();
            ResetTouchdownState();
            run.Log.Add("dailyChests.touchdown", $"{_spec.ChestId} abort=relaunch_unconfirmed");
            return Exit(run, Review("touchdown_relaunch_failed", now));
        }

        _z = _touchdownAscendBaseZ + _touchdownAscendTotalMeters;
        _returnZ = TargetZ;
        if (_touchdownWasGrounded) _game.ConfirmLaunch(_touchdownAscendStartMs);
        run.Log.Add("dailyChests.touchdown", $"{_spec.ChestId} relaunched z={_z:F2} targetZ={TargetZ:F2}");
        return FinishTouchdownToResweep(now, run);
    }

    private HandoffStepResult FinishTouchdownToResweep(long now, RunContext run)
    {
        double? sawHeading = _touchdownSawHeading;
        ResetTouchdownState();
        ResetSweepEvidence();
        _angle = 0;
        _angleTurns = 0;
        _blindAngle = -1;
        _sweepBestScore = 0;
        _sweepBestBox = null;
        if (sawHeading is { } yaw && double.IsFinite(yaw))
            _recheckHeading = yaw;
        _settling = true;
        _stage = HandoffStage.AdjustAltitudeAndSettle;
        _ready = now + _options.SettleMs;
        ClearWait();
        return Pending;
    }

    // Guards against dismounting into a >= 3m cliff drop after overshooting a cliff-edge chest.
    private HandoffStepResult TrySafeDismount(RunContext run, string reason)
    {
        if (_segment.WalkApproach != null || _segment.TouchdownResetsByWaypointIndex != null)
            return Dismount(run);
        var bakedRadii = _options.BakedSafeDismountRadii?.Invoke(_spec.ChestId);
        bool safe = ChestFlightMath.IsSafeToDismount(
            _position, _z, Chest.ToWorld2D(), Chest.Z, bakedRadii, _atlas, _game.NavMesh, _options);
        if (!safe)
        {
            double dist = _position.DistanceTo(Chest.ToWorld2D());
            int sector = ChestFlightMath.DismountSector(Chest.ToWorld2D(), _position);
            string safeR = bakedRadii is { Length: 8 } ? $"{bakedRadii[sector]:F1}m" : "nav";
            run.Log.Add("dailyChests.dismount",
                $"{_spec.ChestId} blocked_drop reason={reason} dist={dist:F1}m sec={sector} safeR={safeR} z={_z:F1} chestZ={Chest.Z:F1}");
            return Exit(run, Review("unsafe_dismount_drop", run.NowMs));
        }
        return Dismount(run);
    }
}
