using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace APAPNext.Games.AzurPromilia.Perception;

public sealed class SpecialKiboClassifier : IDisposable
{
    public readonly record struct Scores(float Egg, float SpecialKibo, float OtherIcon, float Background);
    private readonly InferenceSession session;
    public bool IsWorld { get; }

    public SpecialKiboClassifier(string modelPath)
    {
        using var options = new SessionOptions { IntraOpNumThreads = 1 };
        session = new InferenceSession(modelPath, options);
        var meta = session.ModelMetadata.CustomMetadataMap;
        if (!meta.TryGetValue("classes", out var labels) || labels != "egg,special_kibo,other_icon,background" ||
            !meta.TryGetValue("source", out var source) || source is not ("special_kibo_cnn" or "world_buoy_cnn"))
        {
            session.Dispose();
            throw new InvalidDataException("Unexpected icon model");
        }
        IsWorld = source == "world_buoy_cnn";
    }

    public Scores Predict(Mat frame, double cx, double cy) => Predict(frame, cx, cy, out _);

    public Scores Predict(Mat frame, double cx, double cy, out byte[] patch)
    {
        if (frame.Type() != MatType.CV_8UC3 && frame.Type() != MatType.CV_8UC4)
            throw new ArgumentException("Expected 8-bit BGR or BGRA");
        if (!(cx >= 0 && cx < frame.Width && cy >= 0 && cy < frame.Height))
            throw new ArgumentOutOfRangeException(nameof(cx));
        double scale = frame.Height / 1080.0;
        double half = IsWorld ? Math.Max(14, Math.Round(22 * scale)) : Math.Max(6, 16 * scale);
        if (IsWorld) { cx = Math.Round(cx); cy = Math.Round(cy); }
        int left = (int)Math.Round(cx - half), right = (int)Math.Round(cx + half);
        int top = (int)Math.Round(cy - half), bottom = (int)Math.Round(cy + half);
        using var crop = frame.SubMat(Math.Max(0, top), Math.Min(frame.Height, bottom),
            Math.Max(0, left), Math.Min(frame.Width, right));
        using var rgb = new Mat();
        Cv2.CvtColor(crop, rgb, frame.Channels() == 4 ? ColorConversionCodes.BGRA2RGB : ColorConversionCodes.BGR2RGB);
        using var padded = new Mat();
        if (!IsWorld)
            Cv2.CopyMakeBorder(rgb, padded, Math.Max(0, -top), Math.Max(0, bottom - frame.Height),
                Math.Max(0, -left), Math.Max(0, right - frame.Width), BorderTypes.Replicate | BorderTypes.Isolated);
        using var small = new Mat();
        Cv2.Resize(IsWorld ? rgb : padded, small, new Size(32, 32), interpolation: InterpolationFlags.Area);
        patch = new byte[32 * 32 * 3];
        System.Runtime.InteropServices.Marshal.Copy(small.Data, patch, 0, patch.Length);
        var input = new DenseTensor<float>([1, 3, 32, 32]);
        for (int y = 0; y < 32; y++)
        for (int x = 0; x < 32; x++)
        {
            var pixel = small.At<Vec3b>(y, x);
            for (int c = 0; c < 3; c++) input[0, c, y, x] = pixel[c] / 255f;
        }
        using var output = session.Run([NamedOnnxValue.CreateFromTensor("rgb", input)]);
        var p = output.Single().AsTensor<float>();
        return new(p[0, 0], p[0, 1], p[0, 2], p[0, 3]);
    }

    public void Dispose() => session.Dispose();
}
