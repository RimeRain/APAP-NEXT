using APAPNext.Core.Vision;
using Microsoft.ML.OnnxRuntime;
using OpenCvSharp;
using System.Security.Cryptography;

namespace APAPNext.Games.AzurPromilia;

public sealed record HeadingVector(float Sin, float Cos)
{
    public double Strength => Math.Min(1, Math.Sqrt(Sin * Sin + Cos * Cos));
    public double WorldDegrees => (Math.Atan2(Sin, Cos) * 180 / Math.PI + 360) % 360;
    public double Bearing => (450 - WorldDegrees) % 360;
}

public sealed class ArrowHeading : IDisposable
{
    private readonly InferenceSession session;

    public ArrowHeading(byte[] model)
    {
        if (Convert.ToHexString(SHA256.HashData(model)) != "F39ACBE537FA038E8CE2290E894C816446E6A79F69EB60EBA5C09F79B60149E9")
            throw new InvalidDataException("朝向模型版本不符");
        using var options = new SessionOptions { IntraOpNumThreads = 1 };
        session = new InferenceSession(model, options);
    }

    // A strong vector alone does not confirm the HUD is visible.
    public HeadingVector? Read(FrameSnapshot frame, MinimapFix fix)
    {
        return fix.FrameTime == frame.ReceivedAt ? ReadHud(frame) : null;
    }

    public HeadingVector? ReadHud(FrameSnapshot frame)
    {
        var view = frame.Content;
        double scale = view.Height / 1080.0;
        int side = (int)Math.Round(33 * scale);
        int left = (int)Math.Round(144.5 * view.Width / 1920 - 16.5 * scale);
        int top = (int)Math.Round(107 * scale);
        if (side < 8 || left < 0 || left + side > view.Width || top + side > view.Height) return null;
        var bytes = new byte[side * side * 4];
        for (int row = 0; row < side; row++)
            frame.Bgra.Span.Slice((view.Top + top + row) * frame.Stride + (view.Left + left) * 4, side * 4)
                .CopyTo(bytes.AsSpan(row * side * 4));
        using var patch = Mat.FromPixelData(side, side, MatType.CV_8UC4, bytes);
        var result = Infer(patch);
        return result.Strength >= 0.70 ? result : null;
    }

    public HeadingVector Infer(Mat bgra)
    {
        using var rgb = new Mat();
        Cv2.CvtColor(bgra, rgb, ColorConversionCodes.BGRA2RGB);
        using var resized = new Mat();
        Cv2.Resize(rgb, resized, new Size(32, 32), 0, 0, InterpolationFlags.Area);
        var data = new float[3072];
        for (int i = 0; i < 1024; i++)
        {
            var p = resized.At<Vec3b>(i / 32, i % 32);
            data[i] = p.Item0 * (1f / 255);
            data[i + 1024] = p.Item1 * (1f / 255);
            data[i + 2048] = p.Item2 * (1f / 255);
        }
        using var tensor = OrtValue.CreateTensorValueFromMemory(data, [1, 3, 32, 32]);
        using var options = new RunOptions();
        using var outputs = session.Run(options, new Dictionary<string, OrtValue> { ["rgb"] = tensor }, ["z4"]);
        var vector = outputs.First().GetTensorDataAsSpan<float>();
        return new(vector[0], vector[1]);
    }

    public void Dispose() => session.Dispose();
}
