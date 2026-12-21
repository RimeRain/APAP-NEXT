using Apap.Core;

namespace Apap.Games.AzurPromilia;

public sealed record PatrolDuration(long DurationMs, int Samples)
{
    public static string Key(Route route, bool precise) =>
        (route.SpatialVersion != null && precise ? "precise:" : "standard:") + route.ContentKey();

    public static PatrolDuration For(Route route, bool precise, ILookup<string, long> history,
        double walkingSpeed, double panel, TerrainGrid? terrain)
    {
        var recent = history[Key(route, precise)].Take(5).ToArray();
        if (recent.Length > 0) return new((long)Math.Round(recent.Average()), recent.Length);

        double scale = Math.Clamp(panel / 900, .55, 1.85);
        double flightSpeed = (route.MapId == "felis" ? 6.7 : 7.6) * scale;
        var first = route.Points[0];
        double seconds = first.Teleport != null ? 16 : route.Flight ? 2 : 0;
        double? height = terrain?.Elevation(first.Position) + FlightHeight.GroundRise;
        for (int index = 0; index < route.Points.Length; index++)
        {
            var point = route.Points[index];
            double travel = index == 0 ? 0 : route.Points[index - 1].Position.DistanceTo(point.Position) /
                (point.Travel == Travel.Air ? flightSpeed : walkingSpeed);
            double vertical = 0;
            bool stationary = index == 0 || point.StationaryAltitude;
            if (route.SpatialVersion != null && point.Vertical is { } target)
            {
                var next = target.Absolute(terrain?.Elevation(point.Position));
                if (next - height is double delta)
                {
                    var speed = FlightSpeed.PredictVerticalSpeed((int)Math.Round(panel),
                        delta >= 0 ? VerticalDirection.Up : VerticalDirection.Down,
                        stationary ? AltitudeMode.Stop : AltitudeMode.Smooth);
                    if (speed.HasValue) vertical = Math.Max(0, Math.Abs(delta) - target.Tolerance) / Math.Abs(speed.Value);
                }
                height = next;
            }
            seconds += (stationary ? travel + vertical : Math.Max(travel, vertical)) + (point.DwellSeconds ?? 0);
        }
        if (route.Loop) seconds += route.Points[^1].Position.DistanceTo(first.Position) / walkingSpeed;
        return new(Math.Max(1000, (long)Math.Round(seconds * 1000)), 0);
    }
}
