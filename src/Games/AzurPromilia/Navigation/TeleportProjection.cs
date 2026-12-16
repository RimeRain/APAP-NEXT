using APAPNext.Core.Engine;

namespace APAPNext.Games.AzurPromilia.Navigation;

public readonly record struct TeleportProjection(double X, double Y)
{
    public bool Visible => X is >= .12 and <= .81 && Y is >= .16 and <= .82 &&
        !(X <= .18 && Y <= .20 || X >= .78 && Y <= .26 || X >= .67 && Y >= .78);

    // Keep the complete path in the inset map, away from the top and bottom toolbars.
    // Use a different lane when an icon or panel swallowed the last press.
    public PointerDrag Plan(int attempt, double gain)
    {
        double dx = Math.Clamp((.47 - X) / gain, -.46, .46);
        double dy = Math.Clamp((.50 - Y) / gain, -.39, .39);
        var (cx, cy) = (attempt % 3) switch
        {
            1 => (.425, .435),
            2 => (.545, .565),
            _ => (.485, .50)
        };
        return new(cx - dx / 2, cy - dy / 2, dx, dy);
    }

    public double MeasuredGain(TeleportProjection after, PointerDrag drag)
    {
        double dx = drag.Dx * 1920, dy = drag.Dy * 1080;
        return ((after.X - X) * 1920 * dx + (after.Y - Y) * 1080 * dy) / (dx * dx + dy * dy);
    }

    public static TeleportProjection Project(MapRegistration map, RoutePoint target, int width, int height)
    {
        double dx = target.X - map.Tx, dy = map.Ty - target.Y;
        double d = map.A * map.A + map.B * map.B;
        double x = (map.A * dx + map.B * dy) / d / width;
        double y = (map.A * dy - map.B * dx) / d / height;
        if (!double.IsFinite(x) || !double.IsFinite(y)) throw new InvalidDataException("无效的传送投影");
        return new(x, y);
    }
}
