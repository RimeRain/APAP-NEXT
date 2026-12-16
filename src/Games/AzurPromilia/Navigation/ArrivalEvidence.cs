namespace APAPNext.Games.AzurPromilia.Navigation;

public enum ApproachState { Moving, Suspect, Inside, Arrived }

// Native map units. An implausible sample must not become the reference for the next one.
public sealed class ArrivalEvidence
{
    private RoutePoint? trusted;
    private long last, entered = -1;

    public void Interrupt() => entered = -1;

    public ApproachState Observe(long ms, RoutePoint position, double distance, double radius)
    {
        long gap = ms - last;
        if (!position.IsValid || trusted is { } p && (gap <= 0 ||
            double.Hypot(position.X - p.X, position.Y - p.Y) > 6 + .18 * Math.Min(gap, 500)))
        {
            Interrupt();
            return ApproachState.Suspect;
        }
        trusted = position;
        last = ms;
        if (gap > 250 || distance > radius) Interrupt();
        if (distance > radius) return ApproachState.Moving;
        if (entered < 0) entered = ms;
        return ms - entered >= 35 ? ApproachState.Arrived : ApproachState.Inside;
    }
}
