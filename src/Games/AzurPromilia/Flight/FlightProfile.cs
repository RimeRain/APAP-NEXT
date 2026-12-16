using APAPNext.Core.Vision;
using APAPNext.Games.AzurPromilia.Perception;
using APAPNext.Games.AzurPromilia.Navigation;

namespace APAPNext.Games.AzurPromilia.Flight;

// A height estimate supports catalogue scoring and conservative curve planning.
// Only verified hold intervals contribute, never wall time while the HUD was missing.
public sealed class FlightProfile(PatrolMap? map, int baseline)
{
    private double? altitude;
    private long? grounded;
    private double held, candidate = 1;
    private int consecutive;
    private long lastSample = -1;
    private long synced, ratioAt, lastVertical = -1;
    private double uncertainty = 2;
    public bool CorrectHeight(long now, long start, long end, double z, double sigma)
    {
        if (held != 0 || start <= lastVertical || start <= synced || end < start || end > now || now - start > 4000 ||
            !double.IsFinite(z) || !(sigma is > 0 and <= 30) || altitude is not double old || Math.Abs(old - z) > 40)
            return false;
        double prior = 1 / (uncertainty * uncertainty), observation = 1 / (sigma * sigma);
        altitude = (old * prior + z * observation) / (prior + observation);
        uncertainty = 1 / Math.Sqrt(prior + observation);
        synced = now;
        return true;
    }
    public double Ratio { get; private set; } = 1;
    public double? Height(long ms) => ms - synced <= 60000 ? altitude : null;
    public void Release() => held = 0;

    public void CreditClimb(long ms, double seconds, bool moving)
    {
        if (seconds <= 0 || seconds > .2) return;
        lastVertical = ms;
        uncertainty += .15 * seconds;
        double dead = moving ? .28 : .34;
        double effective = Math.Max(0, held + seconds - dead) - Math.Max(0, held - dead);
        held += seconds;
        altitude += effective * (moving ? 6.21 : 8.74) * VerticalScale(baseline, Ratio);
    }

    public void Observe(long ms, double? ratio)
    {
        if (ms <= lastSample) return;
        if (ms - lastSample > 1000 || ratio != candidate) consecutive = 0;
        lastSample = ms;
        if (ms - ratioAt > 3000) Ratio = 1;
        if (ratio == null) { consecutive = 0; return; }
        candidate = ratio.Value;
        if (++consecutive >= 3) { Ratio = candidate; ratioAt = ms; }
    }

    public void Update(long ms, RoutePoint pose, RouteStep? current, FlightPosture posture,
        long confirmedMs, int? panel)
    {
        if (current is FlyWaypoint or VerticalHold && posture is FlightPosture.Ground or FlightPosture.MountedGround)
        {
            grounded ??= ms;
            if (ms - grounded >= 150) altitude = null;
        }
        else if (posture == FlightPosture.Airborne && grounded is long landed)
        {
            if (ms - landed >= 150 && altitude == null && map != null)
            {
                altitude = map.Terrain(pose.X, pose.Y) + 4.03;
                synced = ms;
                uncertainty = 2;
            }
            grounded = null;
        }
        else grounded = null;
        if (current is Teleport or Takeoff && map != null)
        {
            var ground = map.Terrain(pose.X, pose.Y);
            altitude = ground + (posture == FlightPosture.Airborne ? 4.03 : 0);
            synced = ms;
            uncertainty = 2;
            held = 0;
        }
        if (current is not VerticalHold h || confirmedMs <= 0 || posture != FlightPosture.Airborne)
        {
            held = 0;
            return;
        }
        lastVertical = ms;
        uncertainty += .15 * confirmedMs / 1000;
        bool up = h.Direction == VerticalDirection.Up;
        double old = held, dead = up ? .34 : .36;
        held += confirmedMs / 1000d;
        double effective = Math.Max(0, held - dead) - Math.Max(0, old - dead);
        altitude += effective * (up ? 8.74 : -8.72) * VerticalScale(panel ?? baseline, Ratio);
    }

    public static double VerticalScale(double speed, double satiety) =>
        Math.Clamp(speed * satiety / 900, .55, 1.85);

    public static double? ReadSatiety(FrameSnapshot f, bool airborne)
    {
        if (!airborne) return null;
        var a = f.Content;
        double sx = a.Width / 1920d, sy = a.Height / 1080d;
        int x = (int)Math.Round(1118 * sx), y = (int)Math.Round(836 * sy);
        int dy = Math.Max(1, (int)Math.Round(sy)), total = 0, green = 0, yellow = 0, red = 0;
        if (a.Width < 320 || a.Height < 180) return null;
        for (int j = y - dy; j <= y + dy; j++)
        for (int i = x - Math.Max(1, (int)Math.Round(2 * sx)); i <= x + Math.Max(4, (int)Math.Round(12 * sx)); i++)
        {
            var px = f.Bgra.Span.Slice((j + a.Top) * f.Stride + (i + a.Left) * 4, 3);
            int b = px[0], g = px[1], r = px[2];
            total++;
            if (Math.Abs(r - 73) <= 22 && Math.Abs(g - 209) <= 22 && Math.Abs(b - 159) <= 22) { green++; continue; }
            if (r >= 233 && Math.Abs(g - 235) <= 22 && Math.Abs(b - 167) <= 22) { yellow++; continue; }
            int v = Math.Max(r, Math.Max(g, b)), d = v - Math.Min(r, Math.Min(g, b));
            if (v < 80 || 255 * d < 75 * v) continue;
            double hue = Math.Round((v == r ? (g - b) * 30d / d : v == g ? 60 + (b - r) * 30d / d : 120 + (r - g) * 30d / d) + 180) % 180;
            if (hue is >= 60 and <= 95) green++;
            else if (hue is >= 15 and <= 35 && v >= 170) yellow++;
            else if (hue <= 10 || hue >= 170) red++;
        }
        return green >= .6 * total ? 1 : yellow >= .6 * total ? .8 : red >= .6 * total ? .5 : null;
    }
}
