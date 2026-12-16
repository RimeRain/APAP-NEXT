using APAPNext.Games.AzurPromilia.Perception;

namespace APAPNext.Games.AzurPromilia.Navigation;

// The incoming and outgoing legs must be adjacent. No nearest-point search through a crossing route.
public sealed class FlightCorridor
{
    private (long Time, RoutePoint Point, double Sigma)? previous;
    public void Reset() => previous = null;

    public bool Ordered(long ms, RoutePoint position, double sigma, FlyWaypoint from, FlyWaypoint goal,
        double units, double speed)
    {
        var prior = previous;
        previous = null;
        double dx = goal.X - from.X, dy = goal.Y - from.Y;
        double length = double.Hypot(dx, dy);
        if (length < goal.ArrivalRadius || !(sigma is > 0 and <= 2.5) ||
            double.Hypot(position.X - goal.X, position.Y - goal.Y) > goal.ArrivalRadius ||
            Math.Abs((position.X - goal.X) * dy - (position.Y - goal.Y) * dx) / length + sigma * units > goal.ArrivalRadius)
            return false;
        previous = (ms, position, sigma);
        if (prior is not { } p || ms - p.Time is < 35 or > 550) return false;
        double x = position.X - p.Point.X, y = position.Y - p.Point.Y;
        return x * dx + y * dy > 0 && double.Hypot(x, y) <= units *
            (1.5 * speed * (ms - p.Time) / 1000 + double.Hypot(sigma, p.Sigma));
    }

    public static bool CanCoast(FlyWaypoint a, FlyWaypoint b, FlyWaypoint c, double speed, double rate = 90)
    {
        double direction = Math.Atan2(b.X - a.X, b.Y - a.Y);
        double turn = Math.Abs(CameraCourse.Delta(Math.Atan2(c.X - b.X, c.Y - b.Y) * 180 / Math.PI,
            direction * 180 / Math.PI));
        if (turn <= 12) return true;
        if (turn > 85 || speed <= 0) return false;
        double radius = speed / (Math.Clamp(rate, 25, 120) * Math.PI / 180);
        double half = turn * Math.PI / 360;
        double cut = radius * (1 / Math.Cos(half) - 1);
        double lead = radius * Math.Tan(half) + speed * .45;
        return cut <= .35 * b.ArrivalRadius &&
            2 * Math.Sqrt(Math.Max(0, b.ArrivalRadius * b.ArrivalRadius - cut * cut)) >= speed &&
            lead <= .8 * Math.Min(double.Hypot(b.X - a.X, b.Y - a.Y), double.Hypot(c.X - b.X, c.Y - b.Y));
    }

    // World Y points north. Steering bearings are clockwise, so the lateral correction
    // has the opposite sign to AA's counter-clockwise mathematical angle.
    public static double Pursuit(RoutePoint p, FlyWaypoint a, FlyWaypoint b, FlyWaypoint? next,
        double mps, double units)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, len = double.Hypot(dx, dy);
        if (len < 1e-6) return CameraCourse.Wrap(Math.Atan2(b.X - p.X, b.Y - p.Y) * 180 / Math.PI);
        double ux = dx / len, uy = dy / len;
        double s = Math.Clamp((p.X - a.X) * ux + (p.Y - a.Y) * uy, 0, len);
        double qx = a.X + s * ux, qy = a.Y + s * uy;
        double off = double.Hypot(p.X - qx, p.Y - qy);
        double look = Math.Max(Math.Clamp(1.65 * mps, 9, 22) * units, Math.Min(38 * units, 1.45 * off));
        double tx = b.X, ty = b.Y;
        bool end = true;
        if (len - s > look)
        {
            double h = (p.X - a.X) * ux + (p.Y - a.Y) * uy;
            double lateral = ux * (p.Y - a.Y) - uy * (p.X - a.X);
            double root = h + Math.Sqrt(Math.Max(0, look * look - lateral * lateral));
            double aim = Math.Abs(lateral) <= look && root >= s && root <= len ? root : s + look;
            tx = a.X + aim * ux; ty = a.Y + aim * uy;
            end = false;
        }
        else if (next != null && len - s < look)
        {
            double nx = next.X - b.X, ny = next.Y - b.Y, length = double.Hypot(nx, ny);
            if (length > 1e-6 && (ux * nx + uy * ny) / length >= Math.Cos(55 * Math.PI / 180))
            {
                nx /= length; ny /= length;
                double lateral = nx * (p.Y - b.Y) - ny * (p.X - b.X);
                double root = (p.X - b.X) * nx + (p.Y - b.Y) * ny + Math.Sqrt(Math.Max(0, look * look - lateral * lateral));
                if (Math.Abs(lateral) <= look && root >= 0 && root <= length)
                {
                    tx += root * nx; ty += root * ny;
                    end = false;
                }
            }
        }
        double angle = (end && double.Hypot(tx - p.X, ty - p.Y) < 2 * units
            ? Math.Atan2(ux, uy) : Math.Atan2(tx - p.X, ty - p.Y)) * 180 / Math.PI;
        double xte = (ux * (p.Y - a.Y) - uy * (p.X - a.X)) / units;
        if (Math.Abs(xte) > .25 && len - s > 1.5 * units)
            angle += Math.Clamp(Math.Atan2(.85 * xte, mps + 1.5) * 180 / Math.PI * .12 *
                Math.Clamp((12 - Math.Abs(xte)) / 4, 0, 1), -14, 14);
        return CameraCourse.Wrap(angle);
    }

    public static bool Clear(PatrolMap terrain, RoutePoint pos, double yaw, double distanceMeters,
        double height, double margin = 15)
    {
        double angle = yaw * Math.PI / 180;
        int n = (int)Math.Ceiling(distanceMeters / 4);
        for (int i = 0; i <= n; i++)
        {
            double d = terrain.Units * distanceMeters * i / Math.Max(n, 1);
            var z = terrain.Terrain(pos.X + Math.Sin(angle) * d, pos.Y + Math.Cos(angle) * d);
            if (z == null || height - z < margin) return false;
        }
        return true;
    }

    // Only bridge on an existing W hold, on straight nonterminal legs. Never confirm arrival.
    public static bool CanBridge(RoutePoint last, FlyWaypoint goal, FlyWaypoint next, double units,
        long ms, double age, double yaw, double arrow, TerrainMotion.Velocity? velocity)
    {
        double bearing = Math.Atan2(goal.X - last.X, goal.Y - last.Y) * 180 / Math.PI;
        double exit = Math.Atan2(next.X - goal.X, next.Y - goal.Y) * 180 / Math.PI;
        return age is > 0 and <= .6 && units > 0 && Aligned(velocity, ms, bearing) &&
            Math.Abs(CameraCourse.Delta(arrow, bearing)) <= 6 && Math.Abs(CameraCourse.Delta(yaw, bearing)) <= 6 &&
            Math.Abs(CameraCourse.Delta(exit, bearing)) <= 6 &&
            double.Hypot(next.X - goal.X, next.Y - goal.Y) > units &&
            double.Hypot(goal.X - last.X, goal.Y - last.Y) > goal.ArrivalRadius + units * (10 + 2 * velocity!.Mps);
    }

    public static bool Aligned(TerrainMotion.Velocity? v, long ms, double course) =>
        v is { Mps: >= 2 and <= 18 } && ms / 1000d - v.Time is >= -.002 and <= .6 &&
        Math.Abs(CameraCourse.Delta(v.Bearing, course)) <= 6;
}
