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
    public int SettleMs { get; init; } = 750;
    public int TurnSettleMs { get; init; } = 160;
    public double SweepStepDeg { get; init; } = 45;
    public double AimToleranceDeg { get; init; } = 5;
    public double HorizontalFovDeg { get; init; } = 75;
    public double MountedMetersPerSecond { get; init; } = 8.8;
    public double DismountLeadMeters { get; init; } = .45;
    public double BrakingMeters { get; init; } = 2.0;
    public int MaxForwardMs { get; init; } = 240;
    public int BrakeMs { get; init; } = 55;
    public int BrakeSettleMs { get; init; } = 900;
    public int LandingSettleMs { get; init; } = 350;
    public int TouchdownLimitMs { get; init; } = 600;
    public int DismountSettleMs { get; init; } = 450;
    public string DismountKey { get; init; } = "T";
    public int TapMs { get; init; } = 60;
    public int NudgeMs { get; init; } = 60;
    public int NudgeSettleMs { get; init; } = 140;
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
                     MountedMetersPerSecond, BrakingMeters, DismountLeadMeters }.Any(v => !double.IsFinite(v) || v <= 0) ||
            !double.IsFinite(LaunchLiftMeters) || LaunchLiftMeters < 0 || SweepStepDeg > 45 ||
            AimToleranceDeg * 2 >= SweepStepDeg || SweepStepDeg + 2 * AimToleranceDeg > HorizontalFovDeg ||
            string.IsNullOrWhiteSpace(DismountKey) || SettleMs is < 500 or > 1000 ||
            NudgeRounds is < 1 or > 4 || LaunchRetries is < 1 or > 2 ||
            JumpIntervalMs <= TapMs || LaunchTimeoutMs <= JumpHoldMs + 2 * JumpIntervalMs ||
            RecoveryBudgetMs <= LaunchTimeoutMs || ClickHoverMs < 0 || TouchdownLimitMs <= 0 ||
            new[] { VerticalPulseMs, TapMs, NudgeMs, MaxForwardMs, BrakeMs, JumpHoldMs, EscapeMs }
                .Any(ms => ms is <= 0 or > 2000) ||
            new[] { TurnSettleMs, BrakeSettleMs, LandingSettleMs, DismountSettleMs, NudgeSettleMs, FlightConfirmMs }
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

    // GroundTravel has already consumed the arrival waypoint's signed AltitudeSeconds.
    public static double ArrivalZ(double takeoffGroundZ, ReadOnlySpan<Waypoint> throughArrival, ChestHandoffOptions options)
    {
        double z = takeoffGroundZ + options.LaunchLiftMeters;
        foreach (var point in throughArrival) z = AfterPulse(z, point.AltitudeSeconds, options.Flight);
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
        return (int)Math.Clamp(Math.Floor(1000 * free / options.MountedMetersPerSecond), 0, options.MaxForwardMs);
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
