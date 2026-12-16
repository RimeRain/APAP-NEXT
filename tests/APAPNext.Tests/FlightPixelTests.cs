using APAPNext.Core.Vision;
using APAPNext.Games.AzurPromilia;
using APAPNext.Games.AzurPromilia.Flight;

internal static class FlightPixelTests
{
    public static void Run(Action<bool, string> check)
    {
        foreach (var (w, h, channels) in new[] { (1920, 1080, 3), (1280, 720, 4), (2560, 1440, 4) })
        {
            int stride = (w + 12) * channels, offset = 7 * stride + 9 * channels;
            var bytes = new byte[stride * (h + 7)];
            FlightPosture Detect() => channels == 4
                ? FlightPixelDetector.Detect(new FrameSnapshot(bytes, stride, new(9, 7, w, h)))
                : FlightPixelDetector.Detect(bytes.AsSpan(offset), w, h, stride, channels);
            void Paint(bool space, byte white = 200, byte dark = 155, byte tint = 30)
            {
                var (left, top, right, bottom) = space ? (1792, 603, 1859, 624) : (1836, 639, 1861, 662);
                for (int y = top * h / 1080; y < bottom * h / 1080; y++)
                for (int x = left * w / 1920; x < right * w / 1920; x++)
                {
                    int i = offset + y * stride + x * channels;
                    bool stroke = x % 4 == 0;
                    bytes[i] = bytes[i + 1] = stroke ? dark : white;
                    bytes[i + 2] = stroke ? dark : (byte)(white + tint);
                }
            }
            check(Detect() == FlightPosture.Ground, $"{w} missing hints");
            Paint(true);
            check(Detect() == FlightPosture.Ground, $"{w} Space alone");
            Paint(false);
            check(Detect() == FlightPosture.Airborne, $"{w} both hints at inclusive contrast thresholds");
            Paint(true, 199);
            check(Detect() == FlightPosture.Ground, $"{w} Ctrl alone, white too dim");
            Paint(true, dark: 156);
            check(Detect() == FlightPosture.Ground, $"{w} weak stroke");
            Paint(true, tint: 31);
            check(Detect() == FlightPosture.Ground, $"{w} chromatic highlights");
            Array.Fill(bytes, (byte)255);
            check(Detect() == FlightPosture.Ground, $"{w} white sky");
        }
        check(FlightPixelDetector.Detect([], 1920, 1080, 7680, 4) == FlightPosture.Unknown &&
            FlightPixelDetector.Detect([], 1920, 1080, 1920, 1) == FlightPosture.Unknown, "reject invalid frame");

        double? Displaced(double score, HeadingVector? arrow, bool turning = false)
        {
            var calibration = new CameraCourse(1, 15);
            for (int i = 0; i <= 18; i++)
            {
                if (turning && i == 10) calibration.Mouse(.5, 60, 60);
                calibration.Observe(i * .05, new(i, i * .435, 0, score, .2, 1), arrow, true, calibrating: true);
            }
            return calibration.Camera;
        }
        check(Displaced(.9, null) == 90, "AA displacement fallback during sustained arrow occlusion");
        check(Displaced(.5, null) == null && Displaced(.9, new(1, 0)) == null && Displaced(.9, null, true) == null,
            "weak fixes, contradicting arrow or mouse correction suppress displacement fallback");
        var course = new CameraCourse(1, 15);
        for (int i = 0; i <= 15; i++)
            course.Observe(i * .05, new(i, i * .435, 0, .9, .2, 1), new(0, 1), true, calibrating: true);
        check(course.Camera == 90, "short straight calibration requires matching displacement and arrow");
    }
}
