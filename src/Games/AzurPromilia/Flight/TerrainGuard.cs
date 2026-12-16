using APAPNext.Games.AzurPromilia.Navigation;
using APAPNext.Games.AzurPromilia.Perception;

namespace APAPNext.Games.AzurPromilia.Flight;

// Independent of the route's authored vertical ledger. Times follow capture timestamps.
public sealed class TerrainGuard
{
    private long? alignedAt;
    private long previous = -1, until, cooldown, lastEscape = -45000;
    private int escapes;
    public void Interrupt() { alignedAt = null; until = 0; }

    public bool TryEscape(long ms, bool stalled)
    {
        if (!stalled || escapes >= 2 || ms - lastEscape < 45000) return false;
        escapes++;
        lastEscape = ms;
        return true;
    }

    public bool Climb(PatrolMap map, long ms, RoutePoint pose, FlyWaypoint goal, double heading,
        double height, double speed, double scale)
    {
        if (ms <= previous || ms - previous > 200) Interrupt();
        previous = ms;
        double room = (double.Hypot(goal.X - pose.X, goal.Y - pose.Y) - goal.ArrivalRadius) / map.Units;
        if (!(speed is >= 4 and <= 18 && room > speed * 1.35 && double.IsFinite(height + heading)))
        {
            Interrupt();
            return false;
        }
        alignedAt ??= ms;
        if (ms < until) return true;
        if (ms - alignedAt < 800 || ms < cooldown) return false;
        double top = double.NegativeInfinity;
        double angle = heading * Math.PI / 180;
        for (int i = 0; i < 4; i++)
        {
            double d = Math.Min(room, 14 * i) * map.Units;
            if (map.Terrain(pose.X + d * Math.Sin(angle), pose.Y + d * Math.Cos(angle)) is not double z)
                return false;
            top = Math.Max(top, z);
        }
        double clearance = height - top;
        if (clearance >= 12 || clearance < -30) return false;
        double seconds = Math.Round(Math.Clamp(.28 + (20 - clearance) / (6.21 * scale), .8, 5.5), 1);
        if (!(room > (seconds + 1.35) * speed)) return false;
        until = ms + (long)Math.Round(1000 * seconds);
        cooldown = until + 2800;
        return true;
    }
}
