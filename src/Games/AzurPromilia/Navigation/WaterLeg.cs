namespace APAPNext.Games.AzurPromilia.Navigation;

// Only two independent big-map captures can certify arrival. Integrated coordinates
// stay private to steering and never feed the tracker, scanner or arrival ledger.
public sealed record MapAnchor(string MapId, long Time, double X, double Y, double Margin)
{
    public double Distance(FlyWaypoint goal) => double.Hypot(goal.X - X, goal.Y - Y);
    public bool Covers(FlyWaypoint goal) => double.IsFinite(Margin) && Margin >= 0 &&
        Distance(goal) + Margin <= goal.ArrivalRadius;

    public bool Confirms(MapAnchor next, FlyWaypoint goal) =>
        MapId == next.MapId && Time < next.Time && Covers(goal) && next.Covers(goal) &&
        double.Hypot(next.X - X, next.Y - Y) <= goal.ArrivalRadius * .25;
}

public sealed class WaterLeg(MapAnchor start, FlyWaypoint goal, double unitsPerMeter, int reference)
{
    public Flight.FlightProfile Profile { get; } = new(null, reference);
    public Flight.PanelSpeed Panel { get; } = new(reference);
    private double x = start.X, y = start.Y;
    public double Seconds { get; private set; }
    public double Meters { get; private set; }
    public double Speed { get; private set; } = reference / 100d;
    public double Turn(double bearing) => CameraCourse.Delta(
        Math.Atan2(goal.X - x, goal.Y - y) * 180 / Math.PI, bearing);
    public bool Recheck => Seconds >= 8 || Meters >= 60 ||
        double.Hypot(goal.X - x, goal.Y - y) <= goal.ArrivalRadius * .45;
    public bool Advance(double seconds, double bearing, int? panel)
    {
        if (!(seconds > 0 && seconds <= .2) || !double.IsFinite(bearing) || Recheck) return false;
        var valid = panel is >= 300 and <= 2500 && panel >= reference * .4 && panel <= reference * 1.6;
        Speed = (valid ? panel!.Value : reference) / 100d * Profile.Ratio;
        Seconds += seconds;
        double distance = Speed * seconds;
        Meters += distance;
        double angle = bearing * Math.PI / 180;
        x += Math.Sin(angle) * distance * unitsPerMeter;
        y += Math.Cos(angle) * distance * unitsPerMeter;
        return true;
    }
}
