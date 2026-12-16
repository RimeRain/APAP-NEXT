using APAPNext.Core.Vision;
using APAPNext.Games.AzurPromilia;
using OpenCvSharp;

// Algorithm check against a known crop of the original atlas, not a game capture.
internal static class AtlasOffline
{
    public static int Run(WorldMap map)
    {
        Console.WriteLine($"{map.Id}: units/m={map.UnitsPerMeter} pins={map.Pins.Count}");
        using var scaled = new Mat();
        using (var original = Cv2.ImDecode(map.Png, ImreadModes.Grayscale))
            Cv2.Resize(original, scaled, new Size(2048, 2048), 0, 0, InterpolationFlags.Area);
        using var region = new Mat(scaled, new Rect(480, 540, 1280, 720));
        const int stride = 1300 * 4;
        var pixels = new byte[748 * stride];
        using var padded = Mat.FromPixelData(748, 1300, MatType.CV_8UC4, pixels);
        using var content = new Mat(padded, new Rect(9, 21, 1280, 720));
        Cv2.CvtColor(region, content, ColorConversionCodes.GRAY2BGRA);
        var frame = new FrameSnapshot(pixels, stride, new Viewport(9, 21, 1280, 720));
        var fit = BigMapRegistrar.Register(frame, map);
        double worst = 0;
        foreach (var (x, y) in new[] { (640, 360), (100, 100), (1180, 620) })
        {
            var world = fit.ToWorld(x, y);
            var dx = world.X - (480 + x - 1024) * 4;
            var dy = world.Y - (1024 - 540 - y) * 4;
            worst = Math.Max(worst, Math.Sqrt(dx * dx + dy * dy));
        }
        Console.WriteLine($"Offline atlas: inliers={fit.Inliers}/{fit.Matches}, maxErrorWorld={worst:F3}, limit=4");
        return worst <= 4 ? 0 : 1;
    }
}
