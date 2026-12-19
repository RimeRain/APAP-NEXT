using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.DailyChests;

public sealed record ChestHandoffOptions
{
    public ChestPlannerOptions Flight { get; init; } = new();
    public Func<PlannedChestSegment, double?>? TakeoffGroundZ { get; init; }
    public double LaunchLiftMeters { get; init; } = 0;
    public double AltitudeToleranceMeters { get; init; } = .25;
    public double SurfaceToleranceMeters { get; init; } = 2;
    public int VerticalPulseMs { get; init; } = 300;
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
    public int DashMaxMs { get; init; } = 3200;
    public int DashPulseMs { get; init; } = 350;
    public double DashStopRadiusMeters { get; init; } = 2.2;
    public double DashOvershootMeters { get; init; } = 0.8;
    public int DashMinOvershootMs { get; init; } = 350;
    public double WalkMetersPerSecond { get; init; } = 5.5;
    public int WalkMaxStepMs { get; init; } = 650;
    public int WalkSettleMs { get; init; } = 180;
    public int WalkApproachBudgetMs { get; init; } = 5000;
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
        if (new[] { SurfaceToleranceMeters, AltitudeToleranceMeters, SweepStepDeg, AimToleranceDeg, HorizontalFovDeg,
                     MountedMetersPerSecond, BrakingMeters, DismountLeadMeters, ApproachStallProgressMeters,
                     DashStopRadiusMeters, DashOvershootMeters, WalkMetersPerSecond }.Any(v => !double.IsFinite(v) || v <= 0) ||
            !double.IsFinite(LaunchLiftMeters) || LaunchLiftMeters < 0 || SweepStepDeg > 45 ||
            AimToleranceDeg * 2 >= SweepStepDeg || SweepStepDeg + 2 * AimToleranceDeg > HorizontalFovDeg ||
            string.IsNullOrWhiteSpace(DismountKey) || string.IsNullOrWhiteSpace(SkillEKey) ||
            SkillESettleMs is <= 0 or > 2000 || AttackCooldownMs is < 0 or > 1000 ||
            SettleMs is < 500 or > 1000 ||
            NudgeRounds is < 1 or > 4 || LaunchRetries is < 1 or > 2 ||
            ApproachBudgetMs is <= 0 or > 30000 || ApproachStallLimit is < 1 or > 10 ||
            MaxSweepTurnsPerAngle is < 1 or > 8 ||
            DashMaxMs is < 500 or > 10000 || DashPulseMs is < 100 or > 1000 || DashMinOvershootMs < 0 ||
            WalkMaxStepMs is < 100 or > 2000 || WalkSettleMs <= 0 || WalkApproachBudgetMs is < 500 or > 20000 ||
            DismountRetryMs is < 300 or > 5000 ||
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
    public static double ArrivalZ(double takeoffGroundZ, ReadOnlySpan<Waypoint> throughArrival, ChestHandoffOptions options)
    {
        double z = takeoffGroundZ + options.LaunchLiftMeters;
        foreach (var point in throughArrival) z = AfterHold(z, point.AltitudeSeconds, options.Flight);
        return z;
    }

    public static int VerticalMs(double delta, ChestHandoffOptions options)
    {
        if (Math.Abs(delta) <= options.AltitudeToleranceMeters) return 0;
        double speed = delta > 0 ? options.Flight.AscendMetersPerSecond : options.Flight.DescendMetersPerSecond;
        return Math.Sign(delta) * (int)Math.Clamp(Math.Round(1000 * Math.Abs(delta) / speed), 1, options.VerticalPulseMs);
    }

    public static int ForwardMs(double distance, double radius, ChestHandoffOptions options)
    {
        double free = distance - options.DismountLeadMeters - Math.Max(radius, options.BrakingMeters);
        if (free <= 0) return 0;
        int raw = (int)Math.Floor(1000 * free / options.MountedMetersPerSecond);
        if (raw <= 0 && options.MinForwardMs <= 0) return 0;
        return Math.Clamp(raw, options.MinForwardMs, options.MaxForwardMs);
    }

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
