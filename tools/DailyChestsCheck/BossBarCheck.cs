using System.Diagnostics;
using Apap.Core;
using Apap.Plugins.DailyChests;
using OpenCvSharp;

internal static class BossBarCheck
{
    private static readonly HashSet<string> Positives = new(StringComparer.OrdinalIgnoreCase)
    {
        "f11_115334_261_n0001_3840x2160.png",
        "f11_115336_927_n0002_3840x2160.png",
        "f11_115405_670_n0003_3840x2160.png",
        "f11_115407_332_n0004_3840x2160.png"
    };

    public static int Run(string directory)
    {
        if (!Directory.Exists(directory)) return 2;
        var paths = Directory.GetFiles(directory, "*.png").Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if (paths.Length == 0) return 2;
        BossBarOptions.Default.Validate();
        bool native = Test(paths, false);
        bool scaled = Test(paths, true);
        return native && scaled ? 0 : 1;
    }

    private static bool Test(string[] paths, bool scaled)
    {
        int found = 0, positive = 0, falseHits = 0;
        var times = new List<double>();
        foreach (var path in paths)
        {
            string name = Path.GetFileName(path);
            using var bgr = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Color);
            if (bgr.Empty())
            {
                Console.Error.WriteLine($"Cannot decode {name}");
                return false;
            }
            if (scaled)
            {
                int width = (int)Math.Round(bgr.Width * 1080.0 / bgr.Height);
                Cv2.Resize(bgr, bgr, new Size(width, 1080), 0, 0, InterpolationFlags.Area);
            }
            using var bgra = new Mat();
            Cv2.CvtColor(bgr, bgra, ColorConversionCodes.BGR2BGRA);
            int w = bgra.Width, h = bgra.Height;
            using var frame = new Frame(0, times.Count + 1, 0, w, h, w * 4, bgra.AsSpan<byte>().ToArray(),
                new(0, 0, w, h), CaptureMode.Auto, pooled: false);
            var reading = ChestPerceptionEngine.DetectBossHpBar(frame);
            // Amortize clock jitter. Image decoding and conversion are not part of the BGRA probe.
            const int repeats = 32;
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < repeats; i++) reading = ChestPerceptionEngine.DetectBossHpBar(frame);
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds / repeats;
            times.Add(ms);
            bool expected = Positives.Contains(name);
            if (expected) positive++;
            if (reading.Hit)
            {
                if (expected) found++;
                else falseHits++;
            }
            Console.WriteLine($"{name} fill={reading.FillRatio:F4} run={reading.MaxContiguousRunRatio:F4} " +
                $"above={reading.AboveRedRatio:F4} hit={reading.Hit} ms={ms:F4}");
        }
        times.Sort();
        Console.WriteLine($"boss={(scaled ? "1080p" : "native")} total={paths.Length} detected={found + falseHits} positives={found}/{positive} " +
            $"falsePositives={falseHits}/{paths.Length - positive} medianMs={times[times.Count / 2]:F4} " +
            $"meanMs={times.Average():F4} maxMeanMs={times[^1]:F4} repeatsPerImage=32");
        return found == Positives.Count && paths.Length - positive >= 42 && falseHits == 0 && times[^1] < 1;
    }
}
