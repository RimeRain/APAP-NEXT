using OpenCvSharp;

namespace APAPNext.Games.AzurPromilia.Perception;

// Relative terrain motion is never an absolute fix. A blank sea gives no evidence.
public sealed class TerrainMotion : IDisposable
{
    private readonly Mat key = new();
    private readonly Mat window = new(160, 160, MatType.CV_32FC1);
    private double then, last = -1, emitted = -1;
    private bool valid;
    public sealed record Velocity(double Time, double East, double North, double Response)
    {
        public double Mps => double.Hypot(East, North);
        public double Bearing => CameraCourse.Wrap(Math.Atan2(East, North) * 180 / Math.PI);
    }
    public Velocity? Latest { get; private set; }

    private readonly double ppm;
    public TerrainMotion(double pixelsPerMeter = 92.8 / 60)
    {
        ppm = pixelsPerMeter;
        for (int y = 0; y < 160; y++)
            for (int x = 0; x < 160; x++)
            {
                double r = double.Hypot(x - 80, y - 80);
                window.Set(y, x, (float)Math.Clamp(Math.Min(r - 26, 80 - r) / 8, 0, 1));
            }
    }

    public void Reset()
    {
        Latest = null;
        then = 0;
        emitted = last = -1;
        valid = false;
    }

    public void Observe(Mat gray, double time)
    {
        if (time <= last) return;
        last = time;
        if (time - then > 1.2) Latest = null;
        if (valid && (time - then < .30 || time - emitted < .2)) return;
        using var scaled = new Mat();
        Cv2.Resize(gray, scaled, new Size(167, 167));
        using var roi = new Mat(scaled, new Rect(3, 3, 160, 160));
        using var current = new Mat();
        roi.ConvertTo(current, MatType.CV_32FC1);
        using var low = new Mat();
        Cv2.GaussianBlur(current, low, new Size(0, 0), 6);
        Cv2.GaussianBlur(current, current, new Size(0, 0), .8);
        Cv2.Subtract(current, low, current);
        Cv2.Multiply(current, window, current);
        Cv2.MeanStdDev(current, out _, out Scalar sd);
        if (sd.Val0 < 1.5) { Latest = null; valid = false; return; }
        double dt = time - then;
        if (valid && dt <= 1.2)
        {
            using var none = new Mat();
            emitted = time;
            var d = Cv2.PhaseCorrelate(key, current, none, out var response);
            double scale = 1 / (ppm * dt);
            var v = new Velocity(time, -d.X * scale, d.Y * scale, response);
            Latest = response >= .22 && v.Mps is >= 0 and <= 25 ? v : null;
            if (dt < .55) return;
        }
        current.CopyTo(key);
        valid = true;
        then = time;
    }
    public void Dispose() { window.Dispose(); key.Dispose(); }
}
