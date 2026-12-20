using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.DailyChests;

public sealed record ChestHandoffOptions
{
    public ChestPlannerOptions Flight { get; init; } = new();
    public Func<string, double?>? BakedStandingZ { get; init; }
    public Func<PlannedChestSegment, double?>? TakeoffGroundZ { get; init; }
    public double LaunchLiftMeters { get; init; } = 0;
    public double AltitudeToleranceMeters { get; init; } = .25;
    public double SurfaceToleranceMeters { get; init; } = 2;
    public double MaxStandingSlopeRatio { get; init; } = 0.5;
    public double MaxStandingSlopeDeltaMeters { get; init; } = 6.0;
    public int VerticalPulseMs { get; init; } = 300;
    public int MaxVerticalHoldMs { get; init; } = 1800;
    public int SettleMs { get; init; } = 500;
    public int TurnSettleMs { get; init; } = 150;
    public int CombatTurnSettleMs { get; init; } = 90;
    public double SweepStepDeg { get; init; } = 45;
    public bool SweepFullCircle { get; init; } = false;
    public int MaxSweepTurnsPerAngle { get; init; } = 3;
    public double AimToleranceDeg { get; init; } = 5;
    public double HorizontalFovDeg { get; init; } = 75;
    public double MountedMetersPerSecond { get; init; } = 8.8;
    public double DismountLeadMeters { get; init; } = .45;
    public double BrakingMeters { get; init; } = 2.0;
    public int MinForwardMs { get; init; } = 0;
    public int MaxForwardMs { get; init; } = 520;
    public int BrakeMs { get; init; } = 55;
    public int BrakeSettleMs { get; init; } = 400;
    public int PromptBrakeSettleMs { get; init; } = 220;
    public int DashMaxMs { get; init; } = 1600;
    public int DashPulseMs { get; init; } = 350;
    public double DashSegmentMeters { get; init; } = 5.5;
    public int DashMinSegments { get; init; } = 2;
    public int DashMaxSegments { get; init; } = 6;
    public double DashMinProgressMeters { get; init; } = 1.0;
    public double DashStopRadiusMeters { get; init; } = 2.2;
    public double DashOvershootMeters { get; init; } = 0.8;
    public int DashMinOvershootMs { get; init; } = 350;
    public double WalkMetersPerSecond { get; init; } = 5.5;
    public int WalkMaxStepMs { get; init; } = 650;
    public int WalkSettleMs { get; init; } = 180;
    public int WalkApproachBudgetMs { get; init; } = 8500;
    public int MaxWalkTurns { get; init; } = 6;
    public double WalkVisualStepDeg { get; init; } = 45;
    public int WalkVisualMaxTurns { get; init; } = 8;
    public int WalkVisualMaxSteps { get; init; } = 6;
    public int WalkVisualMinStepMs { get; init; } = 220;
    public int WalkVisualMaxStepMs { get; init; } = 450;
    public int DismountRetryMs { get; init; } = 1200;
    public int ApproachBudgetMs { get; init; } = 8000;
    public double ApproachStallProgressMeters { get; init; } = 0.5;
    public int ApproachStallLimit { get; init; } = 3;
    public int CameraMissingFallbackMs { get; init; } = 500;
    public int MountUnknownLimitMs { get; init; } = 600;
    public int WaitLogIntervalMs { get; init; } = 1500;
    public int LandingSettleMs { get; init; } = 350;
    public int TouchdownLimitMs { get; init; } = 1800;
    public int DismountSettleMs { get; init; } = 450;
    public int AirInteractFallbackMs { get; init; } = 2000;
    public int AirInteractPromptGoneFallbackMs { get; init; } = 4500;
    public int RewardMinYuni { get; init; } = 200;
    public string DismountKey { get; init; } = "T";
    public string SkillEKey { get; init; } = "E";
    public int SkillESettleMs { get; init; } = 160;
    public int AttackCooldownMs { get; init; } = 45;
    public int TapMs { get; init; } = 60;
    public int NudgeMs { get; init; } = 100;
    public int NudgeSettleMs { get; init; } = 160;
    public int NudgeRounds { get; init; } = 2;
    public int JumpIntervalMs { get; init; } = 180;
    public int JumpHoldMs { get; init; } = 650;
    public int FlightConfirmMs { get; init; } = 300;
    public int LaunchTimeoutMs { get; init; } = 3500;
    public int LaunchRetries { get; init; } = 2;
    public int EscapeMs { get; init; } = 150;
    public int RecoveryBudgetMs { get; init; } = 18000;
    public int ClickHoverMs { get; init; } = 90;

    public void Validate()
    {
        Flight.Validate();
        if (new[] { SurfaceToleranceMeters, AltitudeToleranceMeters, MaxStandingSlopeDeltaMeters, SweepStepDeg, AimToleranceDeg, HorizontalFovDeg,
                     MountedMetersPerSecond, BrakingMeters, DismountLeadMeters, ApproachStallProgressMeters,
                     DashStopRadiusMeters, DashOvershootMeters, DashSegmentMeters, WalkMetersPerSecond }.Any(v => !double.IsFinite(v) || v <= 0) ||
            !double.IsFinite(MaxStandingSlopeRatio) || MaxStandingSlopeRatio is < 0 or > 2.0 ||
            MaxStandingSlopeDeltaMeters < SurfaceToleranceMeters || MaxStandingSlopeDeltaMeters > 20.0 ||
            MaxVerticalHoldMs is < 500 or > 2000 ||
            MaxVerticalHoldMs <= (int)Math.Ceiling(Math.Max(Flight.AscendDeadSeconds, Flight.DescendDeadSeconds) * 1000) + 100 ||
            !double.IsFinite(DashMinProgressMeters) || DashMinProgressMeters < 0 ||
            DashMinSegments < 1 || DashMaxSegments < DashMinSegments || DashMaxSegments > 8 ||
            !double.IsFinite(LaunchLiftMeters) || LaunchLiftMeters < 0 || SweepStepDeg > 45 ||
            AimToleranceDeg * 2 >= SweepStepDeg || SweepStepDeg + 2 * AimToleranceDeg > HorizontalFovDeg ||
            string.IsNullOrWhiteSpace(DismountKey) || string.IsNullOrWhiteSpace(SkillEKey) ||
            SkillESettleMs is <= 0 or > 2000 || AttackCooldownMs is < 0 or > 1000 ||
            SettleMs is < 500 or > 1000 ||
            NudgeRounds is < 1 or > 4 || LaunchRetries is < 1 or > 2 ||
            ApproachBudgetMs is <= 0 or > 30000 || ApproachStallLimit is < 1 or > 10 ||
            MaxSweepTurnsPerAngle is < 1 or > 8 || MaxWalkTurns is < 1 or > 12 ||
            !double.IsFinite(WalkVisualStepDeg) || WalkVisualStepDeg is <= 0 or > 90 ||
            WalkVisualMaxTurns is < 1 or > 16 || WalkVisualMaxSteps is < 1 or > 12 ||
            WalkVisualMinStepMs is < 80 or > 1500 || WalkVisualMaxStepMs < WalkVisualMinStepMs || WalkVisualMaxStepMs > 2000 ||
            DashMaxMs is < 500 or > 10000 || DashPulseMs is < 100 or > 1000 || DashMinOvershootMs < 0 ||
            WalkMaxStepMs is < 100 or > 2000 || WalkSettleMs <= 0 || WalkApproachBudgetMs is < 500 or > 20000 ||
            DismountRetryMs is < 300 or > 5000 ||
            AirInteractFallbackMs is < 500 or > 8000 ||
            AirInteractPromptGoneFallbackMs < AirInteractFallbackMs || AirInteractPromptGoneFallbackMs > 10000 ||
            RewardMinYuni is < 1 or > 100000 ||
            CameraMissingFallbackMs is <= 0 or > 10000 || MountUnknownLimitMs is <= 0 or > 10000 ||
            WaitLogIntervalMs is < 250 or > 30000 ||
            JumpIntervalMs <= TapMs || LaunchTimeoutMs <= JumpHoldMs + 2 * JumpIntervalMs ||
            RecoveryBudgetMs <= LaunchTimeoutMs || ClickHoverMs < 0 || TouchdownLimitMs <= 0 ||
            new[] { VerticalPulseMs, TapMs, NudgeMs, MaxForwardMs, BrakeMs, JumpHoldMs, EscapeMs }
                .Any(ms => ms is <= 0 or > 2000) ||
            MinForwardMs < 0 || MinForwardMs > MaxForwardMs ||
            new[] { TurnSettleMs, CombatTurnSettleMs, BrakeSettleMs, PromptBrakeSettleMs, LandingSettleMs, DismountSettleMs, NudgeSettleMs, FlightConfirmMs }
                .Any(ms => ms <= 0))
            throw new DataError("dailyChests.invalidHandoffOptions");
    }
}

public static class ChestFlightMath
{
    public static double? StandingZ(double? ground, double? obstacle, double expected, double tolerance)
    {
        if (ground is { } g && !double.IsFinite(g)) ground = null;
        if (obstacle is { } roof && double.IsFinite(roof) && Math.Abs(roof - expected) <= tolerance &&
            (!ground.HasValue || Math.Abs(roof - expected) < Math.Abs(ground.Value - expected))) return roof;
        return ground;
    }

    // Guards against 2.5D multi-layer NavMesh cliff drops, bridge underpasses, and cave roofs near a chest.
    public static double ResolveStandingZ(
        double? ground, double? obstacle, double chestZ, double distanceFromChestMeters, ChestHandoffOptions options)
    {
        double dist = double.IsFinite(distanceFromChestMeters) ? Math.Max(0, distanceFromChestMeters) : 0;
        double maxGroundDelta = Math.Clamp(
            options.SurfaceToleranceMeters + dist * options.MaxStandingSlopeRatio,
            options.SurfaceToleranceMeters,
            options.MaxStandingSlopeDeltaMeters);
        double? validGround = ground is { } g && double.IsFinite(g) && Math.Abs(g - chestZ) <= maxGroundDelta ? g : null;
        double? validObstacle = obstacle is { } o && double.IsFinite(o) && Math.Abs(o - chestZ) <= options.SurfaceToleranceMeters ? o : null;
        if (validObstacle is { } roof && (!validGround.HasValue || Math.Abs(roof - chestZ) < Math.Abs(validGround.Value - chestZ)))
            return roof;
        return validGround ?? chestZ;
    }

    public static double AfterPulse(double altitude, double seconds, ChestPlannerOptions flight) =>
        altitude + seconds * (seconds > 0 ? flight.AscendMetersPerSecond : flight.DescendMetersPerSecond);

    // Stop-mode vertical holds include FlightSpeed's measured startup dead time before steady-state rate applies.
    public static double AfterHold(double altitude, double seconds, ChestPlannerOptions flight)
    {
        if (seconds == 0) return altitude;
        bool up = seconds > 0;
        double dead = up ? flight.AscendDeadSeconds : flight.DescendDeadSeconds;
        double effective = Math.Max(0, Math.Abs(seconds) - dead);
        double rate = up ? flight.AscendMetersPerSecond : flight.DescendMetersPerSecond;
        return altitude + Math.CopySign(effective * rate, seconds);
    }

    // GroundTravel has already consumed the arrival waypoint's signed AltitudeSeconds.
    public static double ArrivalZ(double takeoffGroundZ, ReadOnlySpan<Waypoint> throughArrival, ChestHandoffOptions options,
        double? launchLiftOverride = null, IReadOnlyDictionary<int, ChestCheckpointSpec>? checkpoints = null)
    {
        double z = takeoffGroundZ + (launchLiftOverride ?? options.LaunchLiftMeters);
        for (int i = 0; i < throughArrival.Length; i++)
        {
            z = AfterHold(z, throughArrival[i].AltitudeSeconds, options.Flight);
            if (checkpoints != null && checkpoints.TryGetValue(i, out var cp) && cp.ViewpointAltitudeAboveChestMeters < 0)
                z = Math.Max(z, cp.ChestPosition.Z);
        }
        return z;
    }

    public static int VerticalMs(double delta, ChestHandoffOptions options)
    {
        if (Math.Abs(delta) <= options.AltitudeToleranceMeters) return 0;
        double speed = delta > 0 ? options.Flight.AscendMetersPerSecond : options.Flight.DescendMetersPerSecond;
        return Math.Sign(delta) * (int)Math.Clamp(Math.Round(1000 * Math.Abs(delta) / speed), 1, options.VerticalPulseMs);
    }

    // Computes a single continuous hold duration matching AfterHold startup dead time and steady-state speed.
    public static int VerticalHoldMs(double delta, ChestHandoffOptions options)
    {
        if (!double.IsFinite(delta) || Math.Abs(delta) <= options.AltitudeToleranceMeters) return 0;
        bool up = delta > 0;
        double rate = up ? options.Flight.AscendMetersPerSecond : options.Flight.DescendMetersPerSecond;
        double dead = up ? options.Flight.AscendDeadSeconds : options.Flight.DescendDeadSeconds;
        int rawMs = (int)Math.Round(1000 * (dead + Math.Abs(delta) / rate));
        return Math.Sign(delta) * Math.Clamp(rawMs, 1, options.MaxVerticalHoldMs);
    }

    public static int ForwardMs(double distance, double radius, ChestHandoffOptions options)
    {
        double free = distance - options.DismountLeadMeters - Math.Max(radius, options.BrakingMeters);
        if (free <= 0) return 0;
        int raw = (int)Math.Floor(1000 * free / options.MountedMetersPerSecond);
        if (raw <= 0 && options.MinForwardMs <= 0) return 0;
        return Math.Clamp(raw, options.MinForwardMs, options.MaxForwardMs);
    }

    public readonly record struct WalkStepPlan(string? Key, int DurationMs, bool AbortWalk);
    public readonly record struct WalkProgressResult(double BestDistance, int Stalls, bool Aborted);
    public readonly record struct WalkVisualPlan(string Action, double YawDeg, int DurationMs);

    public static double MountedTeleportLift(double takeoffInitialLiftMeters) =>
        Math.Clamp(takeoffInitialLiftMeters - 1.0, 3.0, 12.0);

    public static double DepartureClearMountedLift(double clearLaunchLiftMeters) =>
        Math.Clamp(clearLaunchLiftMeters - 1.0, 0.0, 6.0);

    // When a departure-clear segment launches from foot via 3-Space (TakeoffInitialLiftMeters),
    // trim the excess lift back down to clearLaunchLiftMeters before horizontal exit.
    public static double DepartureClearGroundLaunchAdjustSeconds(double clearLaunchLiftMeters, ChestPlannerOptions flight)
    {
        double delta = clearLaunchLiftMeters - flight.TakeoffInitialLiftMeters;
        if (!double.IsFinite(delta) || Math.Abs(delta) <= 0.25) return 0;
        bool up = delta > 0;
        double rate = up ? flight.AscendMetersPerSecond : flight.DescendMetersPerSecond;
        double dead = up ? flight.AscendDeadSeconds : flight.DescendDeadSeconds;
        return Math.CopySign(Math.Round(dead + Math.Abs(delta) / rate, 2), delta);
    }

    public static WalkVisualPlan PlanWalkVisual(
        ChestDetectionBox? box, int scanTurns, int visualSteps, int aimTurns, ChestHandoffOptions options)
    {
        if (box != null)
        {
            if (visualSteps >= options.WalkVisualMaxSteps)
                return new("done", 0, 0);
            double offset = (box.CenterX - 0.5) * options.HorizontalFovDeg;
            if (Math.Abs(offset) > options.AimToleranceDeg * 1.5 && aimTurns < 3)
                return new("turn", offset, 0);
            double farFactor = Math.Clamp((0.82 - box.CenterY) / 0.35, 0, 1);
            int ms = (int)Math.Round(options.WalkVisualMinStepMs +
                farFactor * (options.WalkVisualMaxStepMs - options.WalkVisualMinStepMs));
            return new("forward", 0, ms);
        }
        if (scanTurns < options.WalkVisualMaxTurns)
            return new("turn", options.WalkVisualStepDeg, 0);
        return new("done", 0, 0);
    }

    public static int PlanDashSegments(double distanceMeters, ChestHandoffOptions options)
    {
        if (!double.IsFinite(distanceMeters) || distanceMeters <= options.DashStopRadiusMeters)
            return 0;
        int needed = (int)Math.Ceiling(distanceMeters / options.DashSegmentMeters);
        return Math.Clamp(needed, options.DashMinSegments, options.DashMaxSegments);
    }

    public static int PlanDashSegmentMs(double distanceMeters, ChestHandoffOptions options)
    {
        if (!double.IsFinite(distanceMeters) || distanceMeters <= options.DashStopRadiusMeters)
            return 0;
        if (distanceMeters >= options.DashSegmentMeters)
            return options.DashMaxMs;
        double ratio = Math.Clamp(distanceMeters / options.DashSegmentMeters, 0.35, 1.0);
        return Math.Clamp((int)Math.Ceiling(options.DashMaxMs * ratio), 500, options.DashMaxMs);
    }

    public static bool ShouldStopDashRetry(
        double currentDistance, double segmentStartDistance, int segmentsDone, int segmentLimit, ChestHandoffOptions options)
    {
        if (segmentsDone >= segmentLimit) return true;
        if (segmentsDone > 0 && double.IsFinite(segmentStartDistance) &&
            segmentStartDistance - currentDistance < options.DashMinProgressMeters)
            return true;
        return false;
    }

    public static WalkProgressResult EvaluateWalkProgress(
        double distance, double bestDistance, int stalls, bool movedSinceLastEval, ChestHandoffOptions options)
    {
        if (!double.IsFinite(bestDistance))
            return new(distance, 0, Aborted: false);
        if (!movedSinceLastEval)
            return new(bestDistance, stalls, Aborted: false);
        if (distance > bestDistance + 0.3)
            return new(bestDistance, options.ApproachStallLimit, Aborted: true);
        if (distance + options.ApproachStallProgressMeters < bestDistance)
            return new(distance, 0, Aborted: false);
        int nextStalls = stalls + 1;
        return new(bestDistance, nextStalls, Aborted: nextStalls >= options.ApproachStallLimit);
    }

    public static WalkStepPlan PlanWalkStep(
        double distance, double bestDistance, int hops, bool afterDash, bool hasCamera, ChestHandoffOptions options)
    {
        if (hops > 0 && distance > bestDistance + 0.3)
            return new(null, 0, AbortWalk: true);
        if (!hasCamera)
        {
            if (afterDash && hops == 0)
            {
                int backMs = (int)Math.Clamp(Math.Round((distance - 0.8) / options.WalkMetersPerSecond * 1000), 180, 320);
                return new("backward", backMs, AbortWalk: false);
            }
            return new(null, 0, AbortWalk: true);
        }
        int forwardMs = (int)Math.Clamp(Math.Round((distance - 0.8) / options.WalkMetersPerSecond * 1000), 180, options.WalkMaxStepMs);
        return new("forward", forwardMs, AbortWalk: false);
    }

    public static string NudgeDirection(int stepIndex, bool afterDash) => (stepIndex & 3) switch
    {
        0 => afterDash ? "backward" : "forward",
        1 => afterDash ? "left" : "right",
        2 => afterDash ? "right" : "backward",
        _ => afterDash ? "forward" : "left"
    };

    // If pressing F while still airborne leaves the mount flying past the grace window without
    // reward or combat signals, drop out of AwaitReward and dismount to retry from the ground.
    // Wait longer when the F prompt already disappeared (the game likely accepted the open animation).
    public static bool ShouldFallbackAirInteract(
        bool flying, bool awaitingReward, bool hasReward, bool hasThreat, bool alreadyUsed, long elapsedMs,
        int fallbackMs, bool promptVisible = true, int? promptGoneFallbackMs = null)
    {
        int limit = promptVisible ? fallbackMs : Math.Max(fallbackMs, promptGoneFallbackMs ?? fallbackMs);
        return flying && awaitingReward && !hasReward && !hasThreat && !alreadyUsed && elapsedMs >= limit;
    }

    public static bool ShouldCompleteOnLateReward(bool everPressedInteract, RewardEvidence reward, int minYuni) =>
        everPressedInteract && reward.MeetsThreshold(minYuni);

    public static bool ShouldAbortDismount(int dismountTries, long elapsedSinceDismountMs, int retryMs, int maxTries = 3) =>
        dismountTries >= maxTries && elapsedSinceDismountMs >= retryMs;

    // Visit centre and both edges first. Never infer coverage from a submitted turn.
    public static IEnumerable<double> Sweep(double centre, double step, bool forced)
    {
        int steps = (int)Math.Ceiling(45 / step);
        double increment = 45.0 / steps;
        yield return centre;
        for (int i = 1; i <= steps; i++) yield return centre - increment * i;
        for (int i = 1; i <= steps; i++) yield return centre + increment * i;
        if (forced) yield break;
        for (int i = steps + 1; i < 7 * steps; i++) yield return centre + increment * i;
    }
}
