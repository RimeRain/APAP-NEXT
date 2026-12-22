using Apap.Games.AzurPromilia.Vision;
using OpenCvSharp;
using System.Text.Json;

// Offline optical experiment on the user's actual atlas. No game session or input events.
internal static class CameraAtlas
{
    private const int Step = CameraQuality.Step, Directions = CameraQuality.Directions;
    private static readonly int[] Opacities = [12, 15, 18];
    private readonly record struct Pixel(int Hud, int Offset, int[]? Edge, int Alpha);

    // Effective white contribution in thousandths, measured from two aligned captures at 184 px.
    private static int Radial(double radius)
    {
        ReadOnlySpan<int> radii = [16, 24, 32, 39, 45, 51, 57, 63];
        ReadOnlySpan<int> alpha = [242, 199, 156, 114, 82, 52, 28, 12];
        for (int i = 1; i < radii.Length; i++)
            if (radius <= radii[i]) return (int)Math.Round(alpha[i - 1] + (alpha[i] - alpha[i - 1]) *
                (radius - radii[i - 1]) / (radii[i] - radii[i - 1]));
        return alpha[^1];
    }

    // Precompute the 5x5 box-filter footprint. Only the two cone edges need individual taps.
    private static Pixel[] Cone(int width, int degrees, bool radial)
    {
        var pixels = new List<Pixel>();
        for (int y = -47; y <= 47; y += 2)
            for (int x = -47; x <= 47; x += 2)
            {
                if (x * x + y * y is <= 169 or >= 2304) continue;
                var taps = new List<int>();
                for (int j = -2; j <= 2; j++)
                    for (int i = -2; i <= 2; i++)
                    {
                        double angle = Math.Atan2(x + i, -y - j) * 180 / Math.PI;
                        if (Math.Abs(Math.IEEERemainder(angle - degrees, 360)) <= (radial ? 50 : 46)) taps.Add(i + j * width);
                    }
                pixels.Add(new((92 + y) * 184 + 92 + x, x + y * width, taps.Count == 25 ? null : taps.ToArray(),
                    Radial(Math.Sqrt(x * x + y * y))));
            }
        return pixels.ToArray();
    }

    private static void Save(string file, int width, int height, byte[] values)
    {
        using var image = Mat.FromPixelData(height, width, MatType.CV_8UC1, values);
        if (!Cv2.ImEncode(".png", image, out byte[] png)) throw new InvalidDataException(file);
        File.WriteAllBytes(file, png);
    }

    public static int Build(string file, string output, double scale, double mini, string? cache)
    {
        byte[] source = File.ReadAllBytes(file);
        string digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(source));
        using var atlas = Cv2.ImDecode(source, ImreadModes.Grayscale);
        int w = (int)Math.Round(atlas.Width * scale / mini), h = (int)Math.Round(atlas.Height * scale / mini);
        if (w < 152 || h < 152 || (long)w * h > 100_000_000) throw new InvalidDataException("vision.mapScale");
        Directory.CreateDirectory(output);
        using var scaled = new Mat();
        Cv2.Resize(atlas, scaled, new Size(w, h), interpolation: InterpolationFlags.Area);
        if (cache != null)
        {
            using var texture = MiniSearch.Texture(scaled);
            _ = new TerrainQuality(texture, cache, digest);
        }
        scaled.GetArray(out byte[] raw);
        Cv2.Blur(scaled, scaled, new Size(5, 5));
        scaled.GetArray(out byte[] original);
        var cones = Enumerable.Range(0, Directions).Select(d => Cone(w, d * 10, false)).ToArray();
        int cols = (w + Step - 1) / Step, rows = (h + Step - 1) / Step;
        int[] shifts = [0, 1, w + 1, w, w - 1, -1, -w - 1, -w, 1 - w];
        var reports = new List<object>();
        foreach (int opacity in Opacities.Append(0).Append(-1))
        {
            bool radial = opacity <= 0;
            string label = opacity switch { 0 => "radial", -1 => "radial100", _ => opacity.ToString() };
            if (opacity == 0) cones = Enumerable.Range(0, Directions).Select(d => Cone(w, d * 10, true)).ToArray();
            var white = new byte[raw.Length];
            var separation = new byte[w * h];
            byte[] light = [];
            if (!radial)
            {
                for (int i = 0; i < white.Length; i++) white[i] = (byte)(raw[i] + ((255 - raw[i]) * opacity + 50) / 100);
                using var mask = Mat.FromPixelData(h, w, MatType.CV_8UC1, white);
                using var blurred = new Mat();
                Cv2.Blur(mask, blurred, new Size(5, 5));
                blurred.GetArray(out light);
                // Fraction of displaced masked observations brighter than every unmasked alternative.
                Parallel.For(1, h - 1, y =>
                {
                    for (int i = y * w + 1; i < (y + 1) * w - 1; i++)
                    {
                        int high = 0, wins = 0;
                        foreach (int s in shifts) high = Math.Max(high, original[i + s]);
                        foreach (int s in shifts) if (light[i + s] > high) wins++;
                        separation[i] = (byte)((wins * 255 + 4) / 9);
                    }
                });
                Save(Path.Combine(output, $"separation-{opacity}.png"), w, h, separation);
            }
            var correct = new byte[cols * rows];
            var wrong = new byte[cols * rows];
            var valid = new byte[cols * rows];
            var rawCorrect = new byte[cols * rows];
            Parallel.For(0, rows, row =>
            {
                var hud = new byte[184 * 184];
                int y = row * Step + Step / 2;
                for (int col = 0; col < cols; col++)
                {
                    int x = col * Step + Step / 2, cell = row * cols + col, center = y * w + x;
                    if (x < 51 || y < 51 || x >= w - 51 || y >= h - 51) continue;
                    valid[cell] = 255;
                    for (int d = 0; d < Directions; d++)
                    {
                        // Balance all nine offsets across each rotation; vary phase by cell and opacity.
                        int origin = center + shifts[(d + row + col + (radial ? 15 : opacity)) % 9];
                        foreach (var p in cones[d])
                        {
                            int i = origin + p.Offset;
                            if (p.Edge == null) hud[p.Hud] = radial
                                ? (byte)(original[i] + ((255 - original[i]) * p.Alpha + 500) / 1000) : light[i];
                            else if (p.Edge.Length == 0) hud[p.Hud] = original[i];
                            else
                            {
                                int sum = 0;
                                for (int j = -2; j <= 2; j++)
                                    for (int k = -2; k <= 2; k++) sum += raw[i + j * w + k];
                                foreach (int tap in p.Edge) sum += radial ? ((255 - raw[i + tap]) * p.Alpha + 500) / 1000
                                    : white[i + tap] - raw[i + tap];
                                hud[p.Hud] = (byte)((sum + 12) / 25);
                            }
                        }
                        var observation = opacity == -1 ? CameraBearing.Read(original, w, center, hud, 1)
                            : CameraBearing.ReadWindow(original, w, center, hud, 1, 23);
                        if (observation is not { } fix) continue;
                        bool hit = Math.Abs(Math.IEEERemainder(fix.Angle - d * 10, 360)) <= 5;
                        if (hit) rawCorrect[cell]++;
                        if (!fix.Reliable) continue;
                        if (hit) correct[cell]++; else wrong[cell]++;
                    }
                }
            });
            int trials = valid.Count(v => v != 0) * Directions;
            int good = correct.Sum(v => (int)v), bad = wrong.Sum(v => (int)v);
            var report = new
            {
                profile = label,
                trials,
                good,
                bad,
                rejected = trials - good - bad,
                beforeGateCorrect = rawCorrect.Sum(v => (int)v),
                fullySeparated = radial ? (int?)null : separation.Count(v => v == 255),
                interior = (w - 2) * (h - 2)
            };
            Console.WriteLine(JsonSerializer.Serialize(report));
            reports.Add(report);
            if (opacity == -1 && cache != null) CameraQuality.Save(cache, digest, w, h, correct, wrong);
            Save(Path.Combine(output, "valid.png"), cols, rows, valid);
            foreach (var (name, data) in new[] { ("direction", rawCorrect), ("accepted", correct), ("error", wrong) })
            {
                File.WriteAllBytes(Path.Combine(output, $"{name}-{label}.bin"), data);
                Save(Path.Combine(output, $"{name}-{label}.png"), cols, rows,
                    data.Select(v => (byte)((v * 255 + 18) / Directions)).ToArray());
            }
        }
        File.WriteAllText(Path.Combine(output, "summary.json"), JsonSerializer.Serialize(new
        {
            digest,
            w,
            h,
            cols,
            rows,
            scale,
            mini,
            step = Step,
            directions = Directions,
            reports
        }, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }
}
