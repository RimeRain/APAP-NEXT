using Apap.Games.AzurPromilia.Farm;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Base;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void FarmMath()
    {
        Check(LandingScan.Approaching(default, new(9, 0), new(12, 0), 100, 6.5) &&
            !LandingScan.Approaching(default, new(9, 0), new(12, 0), 0, 6.5), "release lead includes frame age");
        Check(!LandingScan.Approaching(default, new(9, 0), new(-20, 0), 100, 6.5) &&
            !LandingScan.Approaching(default, new(9, 0), new(0, 20), 100, 6.5) &&
            !LandingScan.Approaching(default, new(9, 0), new(20, 0), 301, 6.5) &&
            !LandingScan.Approaching(default, new(11, 0), new(30, 0), 200, 6.5), "ignore receding, lateral, stale and excessive lead");
        var stop = new LandingScan(0, 1000, 3);
        stop.TakeBrake(1100);
        stop.ObserveStop(default, 1150);
        stop.ObserveStop(default, 1350);
        stop.ObserveStop(new(1, 0), 1550);
        stop.ObserveStop(new(1, 0), 1550);
        Check(!stop.Settled && stop.TimedOut(3355), "pre-tap, drift and duplicate fixes cannot prove a stop");
        stop.ObserveStop(new(1.3, 0), 1750);
        Check(stop.Settled && !stop.TimedOut(3355), "bounded jitter across fresh fixes confirms braking");
        stop.Resume(4000);
        stop.ObserveStop(new(1.3, 0), 4050);
        Check(!stop.Settled && !stop.TakeBrake(4100), "resume needs fresh evidence without a second tap");
        var cruise = new LandingScan(0, 3000, 4);
        Check(!cruise.TakeBrake(3079) && cruise.NextSlot(3079) == null && cruise.TakeBrake(3100) &&
            cruise.NextSlot(3150) == null && cruise.NextSlot(3300) == 0 && !cruise.TakeBrake(3400),
            "brake once after releasing forward and finish the tap before the first switch");
        var pair = new LandingScan(0, 0, 2);
        Check(pair.TakeBrake(100) && pair.NextSlot(1500) == 0 && pair.NextSlot(3000) == 1 &&
            pair.NextSlot(4500) == 0 && pair.Complete(6000), "two slots return to the first without repeating the second");
        var landing = new LandingScan(100, 200, 3);
        Check(landing.TakeBrake(300), "brake even while the cruise switch is cooling down");
        Check(landing.NextSlot(1599) == null && landing.NextSlot(1600) == 0,
            "landing respects the last cruise switch");
        Check(landing.NextSlot(3099) == null && landing.NextSlot(5000) == 1 && landing.NextSlot(5001) == null,
            "late frames never bunch landing switches");
        landing.Resume(9000);
        Check(landing.NextSlot(10499) == null && landing.NextSlot(10500) == 2 && landing.NextSlot(12000) == 0,
            "resume keeps the slot sequence and restores an observation interval");
        Check(!landing.Complete(13499) && landing.Complete(13500) && landing.NextSlot(15000) == null,
            "observe the last slot before dismounting and never cycle twice");
        Check(!FarmGuard.LaunchFix(1100, 999, 1000) && FarmGuard.LaunchFix(1500, 1000, 1000) &&
            !FarmGuard.LaunchFix(1501, 1000, 1000) && !FarmGuard.LaunchFix(1000, 1001, 1000),
            "launch requires a recent position from this mount attempt, never the previous leg");
        var settle = new LandingSettle();
        Check(!settle.Ready(0, true) && !settle.Ready(100, false) && !settle.Ready(2599, false) &&
            settle.Ready(2600, false), "Opening waits 2.5 seconds from the first unmounted observation");
        Check(!settle.Ready(2700, true) && !settle.Ready(3000, false) && !settle.Ready(5499, false),
            "Returning flight keys restart the landing delay");
        settle.Reset();
        Check(!settle.Ready(9000, false), "A pause or unavailable view cannot finish the landing delay");
        var search = new LockSearch();
        LockAction Probe(long ms, bool star = false, bool target = false, bool exhausted = false) =>
            search.Observe(ms, star, target, exhausted);
        Check(Probe(0) == LockAction.Probe && Probe(999, target: true) == LockAction.Wait &&
            Probe(1000) == LockAction.Probe && Probe(2000) == LockAction.Probe &&
            Probe(2999) == LockAction.Wait && Probe(3000) == LockAction.Leave && search.Attempts == 3,
            "Each of three probes gets a full second; a plate alone cannot lock");
        search.Start();
        Check(Probe(0, true, true) == LockAction.Engage && search.Attempts == 0,
            "An existing lock goes directly to combat without toggling it");
        search.Start();
        Check(Probe(0) == LockAction.Probe && Probe(1000, true) == LockAction.Wait &&
            Probe(5999) == LockAction.Wait && Probe(6000, true) == LockAction.Unlock,
            "A flickering star never restarts the five-second deadline or triggers a retry");
        search.Start();
        Check(Probe(10, true) == LockAction.Wait && Probe(5010) == LockAction.Leave,
            "Never toggle an expired lock back on");
        search.Start();
        Probe(10, true);
        search.Delay(2000);
        Check(Probe(7010, true, true) == LockAction.Engage && Probe(7011, true, true, true) == LockAction.Unlock,
            "HUD gaps suspend recognition, but spot limits take precedence");
        search.Start(opening: true);
        Check(Probe(0) == LockAction.Probe && Probe(999) == LockAction.Wait &&
            Probe(1000) == LockAction.Scan && search.Attempts == 1, "One opening probe before stationary rotation");
        search.Start(opening: true);
        Check(Probe(0, true) == LockAction.Wait && Probe(4999, true) == LockAction.Wait &&
            Probe(5000, true) == LockAction.UnlockThenScan, "Release a visible lock before turning");
        search.Start(opening: true);
        Check(Probe(0, true) == LockAction.Wait && Probe(5000) == LockAction.Scan,
            "No extra middle click when the opening lock vanished");
        search.Start(opening: true);
        Check(Probe(0) == LockAction.Probe && Probe(1000, true, true) == LockAction.Engage,
            "A target at the end of the opening probe skips rotation");
        search.Start(opening: true, landingAt: 10000);
        Check(Probe(12499) == LockAction.Wait && Probe(12660) == LockAction.Probe &&
            Probe(14999) == LockAction.Wait && Probe(15000) == LockAction.Probe &&
            Probe(16999) == LockAction.Wait && Probe(17000) == LockAction.Probe &&
            Probe(17999) == LockAction.Wait && Probe(18000) == LockAction.Scan,
            "Landing retries use absolute offsets even when the first frame arrives late");
        search.Start(opening: true, landingAt: 0);
        Check(Probe(2500) == LockAction.Probe && Probe(5000, true) == LockAction.Wait &&
            Probe(7000) == LockAction.Wait && Probe(9000, true, true) == LockAction.Engage && search.Attempts == 1,
            "A star cancels all remaining landing probes, including a probe due this frame");
        search.Start(opening: true, landingAt: 0);
        Probe(2500);
        search.Delay(3000);
        Check(Probe(7999) == LockAction.Wait && Probe(8000) == LockAction.Probe &&
            Probe(9999) == LockAction.Wait && Probe(10000) == LockAction.Probe,
            "Interrupted observation shifts both remaining probes");
        var gap = new CombatGap();
        Check(!gap.Expired(100) && !gap.Expired(1874) && gap.Reset(3000) == 2900,
            "a 1774 ms cinematic must not exhaust the combat observation budget");
        Check(!gap.Active && !gap.Expired(8000) && !gap.Expired(13999) && gap.Expired(14000),
            "a continuous six-second loss requires review");
        gap.Restart();
        Check(!gap.Expired(90000) && gap.MissingMs(90000) == 0, "resume starts a fresh observation window");
        for (int i = 0; i < 3; i++)
        {
            long start = 90000 + i * 6000;
            Check(!gap.Expired(start) && !gap.Expired(start + 5000) && gap.Reset(start + 5000) == 5000,
                "normal animations credit only the current missing interval");
        }
        Check(!gap.Expired(108000) && !gap.Expired(112999) && gap.Expired(113000),
            "short HUD recoveries cannot extend combat indefinitely");
        gap.Restart();
        Check(!gap.Active && gap.MissingMs(200000) == 0, "a new encounter does not inherit previous losses");
        Check(FarmGuard.Target(false, true, 8, 1199) == TargetState.Wait &&
            FarmGuard.Target(false, true, 8, 1200) == TargetState.Rescan,
            "lingering combo without a visible target requires a scan, not a kill or a chase");
        Check(FarmGuard.Target(false, false, 2, 2000) == TargetState.Wait &&
            FarmGuard.Target(false, false, 4, 1599) == TargetState.Wait &&
            FarmGuard.Target(false, false, 4, 1600) == TargetState.Clear &&
            FarmGuard.Target(true, false, 4, 1600) == TargetState.Visible,
            "clear requires sustained absence over different observations and a returning bar wins");
        Check(!FarmGuard.Cast(false, 20000, 8000) && !FarmGuard.Cast(null, 7999, 8000) &&
            FarmGuard.Cast(null, 8000, 8000) && !FarmGuard.Cast(true, 650, 8000) && FarmGuard.Cast(true, 1200, 8000),
            "a dark skill stays blocked, an unreadable one has a bounded fallback and a lit ring is debounced");
        Check(Enumerable.Range(1, 30).Count(n => FarmGuard.Nudge(n, n * 50, false, false, true, n * 50 + 50)) == 1 &&
            !FarmGuard.Nudge(8, 1800, false, false, true, 1800) && !FarmGuard.Nudge(8, 900, true, false, true, 1000) &&
            !FarmGuard.Nudge(8, 900, false, true, true, 1000), "only one short nudge before prolonged loss, never in map or combat");
        Check(!FarmGuard.Nudge(8, 400, false, false, false, 500) && !FarmGuard.Nudge(8, 400, false, false, true, 2000),
            "a nudge requires prior forward motion and a recent measured fix");
        foreach (int index in new[] { 1, 2 })
        {
            var first = RecoveryLadder.Flight(3, FarmGuard.Left(index, 3, 3)).Moves[1];
            var retry = RecoveryLadder.Flight(4, FarmGuard.Left(index, 4, 3)).Moves[1];
            Check(first.Left == (index == 2) && retry.Left != first.Left, "flight tries the original side then its opposite");
            var ground = RecoveryLadder.Ground(StuckSeverity.Moderate, FarmGuard.Left(index, 2, 2)).Moves;
            Check(ground[0].Kind == RecoveryMoveKind.Back && ground[1].Left == first.Left &&
                ground[1].Left != RecoveryLadder.Ground(StuckSeverity.Severe, FarmGuard.Left(index, 3, 2)).Moves[1].Left,
                "back off, then vary ground escape direction on successive blockages");
        }
        var settings = new FarmSettings();
        var steering = new FarmSteering(settings);
        var straight = steering.Compute(new(0, 0), new(0, -100), 0, 0.055, 12.5);
        Check(straight.MouseDx == 0 && straight.Forward && straight.BearingDeg == 0, "no turn when aimed");
        var turn = steering.Compute(new(0, 0), new(100, 0), 0, 0.055, 12.5);
        Check(turn.MouseDx == 450 && !turn.Forward && turn.YawErrorDeg == 90, "a turn is capped and forward waits");
        // A fresh approach: the derivative term has no history yet.
        steering.Reset();
        Check(steering.Compute(new(0, 0), new(60, -40), 0, 0.055, 12.5) is { Forward: true, MouseDx: 450 }, "forward inside the gate");
        Check(steering.Compute(new(0, 0), new(100, 0), 88, 0.055, 12.5) is { MouseDx: 0, Forward: true }, "deadband skips tiny turns");
        // North is zero: an error of two degrees across the wrap is still inside the deadband.
        Check(steering.Compute(new(0, 0), new(-10, -100), 356.5, 0.055, 12.5).MouseDx == 0, "bearing wraps at north");
        steering.Reset();
        steering.Compute(new(0, 0), new(100, 0), 70, 0.055, 12.5);
        Check(steering.Compute(new(0, 0), new(100, 0), 80, 0.055, 12.5).MouseDx < 0, "a shrinking error brakes the turn");

        SteeringCommand Fly(double yaw, double camera, long now) =>
            steering.Fly(new(0, 0), new(100, 0), yaw, camera, now, 12.5);
        Check(Fly(70, 70, 0).MouseDx > 0 && Fly(80, 80, 55).MouseDx == 0,
            "flight waits for camera response instead of braking in reverse");
        Check(Fly(80, 80, 200).MouseDx is > 0 and < 100, "flight shrinks the next correction");
        Check(Fly(80, 92, 400).MouseDx == 0 && Fly(80, 88, 420).MouseDx == 0,
            "lagging motion cannot turn past a camera already on target");
        Check(Fly(100, 101, 450).MouseDx < 0, "flight can turn left after a confirmed crossing");
        steering.Reset();
        Check(Fly(271, 269, 460).MouseDx != 0, "opposite headings straddling 180 still turn");

        var smoother = new AngleSmoother();
        Close(smoother.Update(350), 350, "first sample passes through");
        Check(smoother.Update(10) is > 358 and < 360, "smoothing averages across north");
        smoother.Reset();
        Close(smoother.Update(90), 90, "reset forgets the history");

        var stuck = new StuckDetector();
        Check(stuck.Update(new(0, 0), true, 0, 100) == StuckSeverity.None && stuck.Update(new(0, 0), true, 3.1, 100) == StuckSeverity.None,
            "a move needs the whole window to count as stuck");
        Check(stuck.Update(new(0.5, 0), true, 3.2, 100) == StuckSeverity.Mild && stuck.ConsecutiveRecoveries == 1,
            "no progress for the window raises mild");
        Check(stuck.Update(new(0.5, 0), true, 6.0, 100) == StuckSeverity.None, "the window starts over after a blockage");
        Check(stuck.Update(new(0.5, 0), true, 6.4, 100) == StuckSeverity.Moderate && stuck.ConsecutiveRecoveries == 2, "second blockage");
        stuck.RecoveryCompleted();
        Check(stuck.Update(new(0.5, 0), true, 7, 100) == StuckSeverity.None && stuck.ConsecutiveRecoveries == 2, "a recovery re-anchors only");
        Check(stuck.Update(new(9, 0), true, 7.1, 91.9) == StuckSeverity.None && stuck.ConsecutiveRecoveries == 0,
            "closing on the target clears the streak");
        Check(stuck.Update(new(9, 0), false, 7.1, 50) == StuckSeverity.None, "a turn in place anchors first");
        Check(stuck.Update(new(9, 0), false, 10.2, 50) == StuckSeverity.Mild, "turning without moving uses the shorter window");

        // A caller may use other numbers and judge turns itself, as a steering that only reports while moving does.
        var patrolStuck = new StuckDetector(2.4, 0, 1.4);
        Check(patrolStuck.Update(new(0, 0), true, 0, 100) == StuckSeverity.None &&
            patrolStuck.Update(new(1, 0), true, 2.3, 99) == StuckSeverity.None, "a shorter window waits like the default one");
        Check(patrolStuck.Update(new(1, 0), true, 2.4, 99) == StuckSeverity.Mild, "the window is a parameter");
        patrolStuck.RecoveryCompleted();
        Check(patrolStuck.Update(new(1, 0), true, 2.5, 99) == StuckSeverity.None && patrolStuck.ConsecutiveRecoveries == 1,
            "a finished rung re-anchors and keeps the streak");
        Check(patrolStuck.Update(new(1, 0), false, 30, 99) == StuckSeverity.None && patrolStuck.ConsecutiveRecoveries == 1,
            "a zero turn window never counts a turn in place");
        Check(patrolStuck.Update(new(2.5, 0), true, 30.1, 97.5) == StuckSeverity.None && patrolStuck.ConsecutiveRecoveries == 1,
            "moving again after a turn re-anchors first");
        Check(patrolStuck.Update(new(4, 0), true, 30.5, 96) == StuckSeverity.None && patrolStuck.ConsecutiveRecoveries == 0,
            "measured progress towards the target clears the streak");
        patrolStuck.Reset();
        Check(patrolStuck.ConsecutiveRecoveries == 0 && patrolStuck.Update(new(4, 0), true, 40, 96) == StuckSeverity.None,
            "a new target clears the streak and re-anchors");
        Check(patrolStuck.Update(new(4, 0), true, 42.3, 96) == StuckSeverity.None &&
            patrolStuck.Update(new(4, 0), true, 42.5, 96) == StuckSeverity.Mild && patrolStuck.ConsecutiveRecoveries == 1,
            "standing still is stuck once the whole window has passed");

        // A caller that moves in short pulses reports each pause; the window only counts the time it commanded a move.
        var pulses = new StuckDetector(2.4, 0, 1.4);
        pulses.Update(new(0, 0), true, 10, 50);
        pulses.Pause(11);
        Check(pulses.Update(new(0, 0), true, 13.3, 50) == StuckSeverity.None,
            "a reported pause is left out: 3.3 s have passed, but only 1 s of move");
        Check(pulses.Update(new(0, 0), true, 15, 50) == StuckSeverity.Mild, "2.7 s of move is stuck");
        pulses.Reset();
        pulses.Update(new(0, 0), true, 0, 50);
        pulses.Pause(0.5);
        pulses.Pause(0.7);
        pulses.Update(new(0, 0), true, 1, 50);
        Check(pulses.Update(new(0, 0), true, 2.8, 50) == StuckSeverity.None && pulses.Update(new(0, 0), true, 3, 50) == StuckSeverity.Mild,
            "a pause is counted once, from its first report until the next move");
        Check(new StuckDetector().Update(new(0, 0), true, 0, 50) == StuckSeverity.None, "an untouched detector anchors on its first update");
        var approach = new StuckDetector();
        for (int i = 0; i < 3; i++)
        {
            Check(approach.Update(new(0, 0), true, 5 * i, 6) == StuckSeverity.None,
                "a long brake does not count toward approach stall time");
            approach.Pause(5 * i + 1);
        }
        Check(approach.Update(new(0, 0), true, 15, 6) == StuckSeverity.None &&
            approach.Update(new(0, 0), true, 15.25, 6) == StuckSeverity.Mild,
            "short approach pulses accumulate even when no single pulse reaches the continuous watchdog");


        Check(RecoveryLadder.Flight(1, false) is { StopFirst: false, LeadSeconds: 0.05, TailSeconds: 0.06 } &&
            RecoveryLadder.Flight(1, false).Moves.SequenceEqual([new RecoveryMove(RecoveryMoveKind.Back, 0.45),
                new RecoveryMove(RecoveryMoveKind.Climb, 1.3, Dash: true)]), "first flight rung backs off and climbs with a dash");
        Check(RecoveryLadder.Flight(2, false).Moves[1] == new RecoveryMove(RecoveryMoveKind.Climb, 2.0, Dash: true), "second flight rung climbs longer");
        Check(RecoveryLadder.Flight(3, true).Moves.SequenceEqual([new RecoveryMove(RecoveryMoveKind.Back, 0.55),
            new RecoveryMove(RecoveryMoveKind.Strafe, 0.65, Left: true), new RecoveryMove(RecoveryMoveKind.Climb, 1.2)]),
            "third flight rung sidesteps first");
        Check(RecoveryLadder.Ground(StuckSeverity.Mild) is { StopFirst: false } &&
            RecoveryLadder.Ground(StuckSeverity.Mild).Moves[0].Kind == RecoveryMoveKind.ForwardJump, "mild ground blockage keeps moving");
        Check(RecoveryLadder.Ground(StuckSeverity.Severe) is { StopFirst: true } &&
            RecoveryLadder.Ground(StuckSeverity.Severe).Moves[1] == new RecoveryMove(RecoveryMoveKind.ForwardStrafe, 0.36),
            "hard ground blockage stops, backs off and jumps to the right");
        Check(RecoveryLadder.TurnStall().Moves[0] == new RecoveryMove(RecoveryMoveKind.Forward, 0.55), "turn stall pushes forward briefly");
        Check(RecoveryLadder.SkipsWaypoint(true, StuckSeverity.Mild, 4) && !RecoveryLadder.SkipsWaypoint(true, StuckSeverity.Severe, 3) &&
            RecoveryLadder.SkipsWaypoint(false, StuckSeverity.Severe, 0) && !RecoveryLadder.SkipsWaypoint(false, StuckSeverity.Moderate, 5),
            "four blocked flights or one severe ground blockage skip the point");

        FarmWaypoint[] points = [new(new(0, 0), false), new(new(30, 0), false), new(new(60, 0), true), new(new(90, 0), false), new(new(95, 0), true)];
        Check(FarmPath.NearestCombatZone(points, 1, new(20, 0), 48) == 2, "nearest combat point inside the early engage radius");
        Check(FarmPath.NearestCombatZone(points, 1, new(20, 0), 35) == -1, "a combat point beyond the radius is not engaged early");
        Check(FarmPath.NearestCombatZone(points, 4, new(95, 0), 48) == 4, "the combat point being approached counts");
        FarmWaypoint[] longer = [.. points, new(new(120, 0), false), new(new(130, 0), true)];
        Check(FarmPath.NearestCombatZone(longer, 6, new(60, 0), 48) == 4, "a combat point more than three behind is not engaged");
        Check(FarmPath.ChainEnd(points, 0) == 2 && FarmPath.ChainEnd(points, 2) == 2 && FarmPath.ChainEnd(points, 3) == 4, "flight chain ends at a combat point");
        Check(FarmPath.ShouldAdvanceTransit(new(30, 0), points[1], points[2], true) && FarmPath.ShouldAdvanceTransit(new(30, 9), points[1], points[2], true),
            "a transit point passes inside ten and a half metres in the air");
        Check(!FarmPath.ShouldAdvanceTransit(new(30, 9), points[1], points[2], false), "on the ground the transit tolerance is tighter");
        Check(FarmPath.ShouldAdvanceTransit(new(40, 4), points[1], points[2], true) && !FarmPath.ShouldAdvanceTransit(new(18, 3), points[1], points[2], true),
            "beyond the tolerance, a transit point only passes once its foot is behind");
        var cleared = new HashSet<int>();
        Check(FarmPath.AdvancePassed(points, 1, new(92, 0), cleared) == 2, "an uncleared combat point ends the look ahead");
        Check(FarmPath.AdvancePassed(points, 1, new(31, 0), cleared) == 2, "a transit point within reach moves on to the next");
        cleared.Add(2);
        Check(FarmPath.AdvancePassed(points, 1, new(62, 0), cleared) == 3, "a cleared combat point within reach is passed");
        Close(FarmPath.EffectiveTimeout(25, 100), 16 + 100 / 6.5, "timeout grows with distance");
        Close(FarmPath.EffectiveTimeout(40, 0), 40, "a longer point limit is kept");
        Close(FarmPath.EffectiveTimeout(25, 1000), 65, "timeout is capped");
        Check(FarmPath.ArrivalRadius(points[2], true, false, settings) == 10 && FarmPath.ArrivalRadius(points[1], true, false, settings) == 6.5 &&
            FarmPath.ArrivalRadius(points[2], false, true, settings) == 4.5 && FarmPath.ArrivalRadius(points[2], false, false, settings) == 6.5,
            "arrival radius by air, ground and landing");
        var led = FarmPath.Lead(new(100, 100), 10, 0, 150, 30);
        Close(led.X, 101.5, "a position is led forward by the measured velocity");
        led = FarmPath.Lead(new(100, 100), 10, 0, 900, 30);
        Close(led.X, 106, "a lead never looks further than 600 ms ahead");
        led = FarmPath.Lead(new(100, 100), 90, 0, 300, 30);
        Close(led.X, 109, "a lead is capped at the craft's speeds");
        led = FarmPath.Lead(new(100, 100), 0, 0, 300, 30);
        Close(led.X, 100, "a standstill is not led");
        Close(led.Y, 100, "a standstill holds the point");
        led = FarmPath.Lead(new(100, 100), double.NaN, 5, 300, 30);
        Close(led.X, 100, "a broken velocity is not led");
        led = FarmPath.Lead(new(100, 100), 10, 0, -5, 30);
        Close(led.X, 100, "no lead for a stale clock");
        Check(FarmPath.FlightScanSlot(false, 50, 100) is null && FarmPath.FlightScanSlot(true, 50, 100) == 1 &&
            FarmPath.FlightScanSlot(false, 150, 100) == 2 && FarmPath.FlightScanSlot(true, 150, 100) == 1, "party slot alternates far from the target");

        bool glitch = true;
        Check(FarmPath.FuseYaw(30, 10, null, new(0, 0), true, true, 0, 0, out glitch) == 30 && !glitch, "camera is used when nothing moved");
        Check(FarmPath.FuseYaw(30, 10, new(0, 0), new(0, -5), true, false, 0, 0, out glitch) == 30 && !glitch, "motion only steers in the air");
        Check(FarmPath.FuseYaw(10, null, new(0, 0), new(0, -5), true, true, 0, 0, out _) is { } blended && blended > 2.9 && blended < 3.1,
            "motion outweighs the camera in the air");
        Check(FarmPath.FuseYaw(80, 10, new(0, 0), new(0, -5), true, true, 0, 0, out glitch) == 0 && glitch, "a camera far from the motion is a glitch");
        Check(FarmPath.FuseYaw(80, 10, null, new(0, 0), false, false, 0, 0, out glitch) == 10 && glitch, "a camera jump without a turn is ignored");
        Check(FarmPath.FuseYaw(80, 10, null, new(0, 0), false, false, 200, 0, out glitch) == 80 && !glitch, "a camera jump after a turn is real");
        Check(FarmPath.FuseYaw(null, 10, null, new(0, 0), false, false, 0, 0, out _) == 10, "the last trusted bearing fills a missing camera");

        var confirm = new ConfirmTracker(4, 3);
        Check(new[] { true, false, true, true, true, false }.Select(confirm.ConfirmCurrent)
            .SequenceEqual([false, false, false, true, true, false]), "a confirmed window still requires a current hit");
        confirm.Reset();
        Check(!confirm.Push(true) && !confirm.Push(true) && confirm.Push(true) && confirm.Push(false) && !confirm.Push(false),
            "three of four frames confirm");
        confirm.Reset();
        Check(!confirm.Push(true) && !confirm.Push(true), "reset empties the window");

        // Heights are never measured: the engine climbs by the difference between recorded heights.
        FarmWaypoint[] heights =
        [
            new(new(0, 0), true, HeightM: 166.2), new(new(0, 30), true, HeightM: 166.4), new(new(0, 60), true, HeightM: 171.8),
            new(new(0, 90), true, HeightM: 159.8), new(new(0, 120), false, HeightM: 156.9), new(new(0, 150), false, HeightM: 155.5),
            new(new(0, 180), true, HeightM: 154.3),
        ];
        var profile = FarmPath.FlightProfile(heights, 0, null);
        Check(profile.PeakM == 166.2 && profile.DistanceM == 0 && profile.End == 0, "a stretch starts at a combat point ends there");
        profile = FarmPath.FlightProfile(heights, 4, new(0, 100));
        Check(profile.PeakM == 156.9 && profile.DistanceM == 20 && profile.End == 6, "transit points reach to the next combat point");
        profile = FarmPath.FlightProfile(heights, 3, new(0, 85));
        Check(profile.PeakM == 159.8 && profile.DistanceM == 5, "distance is measured to the highest point");
        Check(FarmPath.FlightProfile(points, 1, new(0, 0)).PeakM is null, "a line without heights has no profile");

        var big = FarmPath.PlanClimb(settings, 119, 163, null, 30);
        Close(big.HoldS, 51 / 7.0, "a steep step is held for the rise plus seven metres");
        Check(big.Dash && big.CruiseS == 0, "a long climb uses a dash and nothing while flying");
        var small = FarmPath.PlanClimb(settings, 166.4, 171.8, null, 30);
        Check(small is { HoldS: 0.6, Dash: false } && Math.Abs(small.CruiseS - 8.25 / 4.8) < 1e-9, "a small rise hops, then climbs while flying");
        Check(FarmPath.PlanClimb(settings, 165.4, 166.2, null, 0) is { HoldS: 0.65, CruiseS: 0.0 }, "level ground only lifts off");
        Check(FarmPath.PlanClimb(settings, 100, 100, null, 80) is { CruiseS: 0.55 }, "a long level stretch gets a short climb");
        Check(FarmPath.PlanClimb(settings, null, null, 0.75, 10) is { HoldS: 0.75, CruiseS: 0.0 }, "a minimum hop applies without heights");
        Check(FarmPath.PlanClimb(settings, 120, 100, null, 80) is { CruiseS: 0.0 }, "nothing is climbed towards a lower point");
        Check(FarmPath.PlanClimb(settings, 119, 163, null, 200).CruiseS == 5.5, "a high point far away is climbed while flying, capped");
        Close(FarmPath.Descent(7.9), 0, "short drops are left to the landing");
        Close(FarmPath.Descent(8), 0.45, "descent has a minimum");
        Close(FarmPath.Descent(20.1), 14.1 / 14, "descent grows with the drop");
        Close(FarmPath.Descent(43), 1.25, "descent is capped");
    }
}
