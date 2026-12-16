using Microsoft.ML.OnnxRuntime;
using OpenCvSharp;
using System.Security.Cryptography;
using System.Text;

namespace APAPNext.Core.Vision;

public sealed record OcrLine(string Text, double Confidence, Rect Bounds);

// Horizontal HUD text only. All coordinates are relative to the visible content.
public sealed class RoiOcr : IDisposable
{
    private readonly InferenceSession detector, recognizer;
    private readonly string[] alphabet;

    public RoiOcr(string? directory = null)
    {
        var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "APAP-Next", "data", "local-ocr");
        directory ??= Environment.GetEnvironmentVariable("APAP_OCR_DIR")
            ?? (Directory.Exists(fallback) ? fallback : throw new InvalidDataException("Missing APAP_OCR_DIR"));
        byte[] Read(string name, string sha)
        {
            var data = File.ReadAllBytes(Path.Combine(directory, name));
            if (Convert.ToHexString(SHA256.HashData(data)) != sha) throw new InvalidDataException($"Unexpected OCR asset: {name}");
            return data;
        }
        var dict = Read("ppocrv5_dict.txt", "1EA29636956177E400AF712D9782E7693F3FB25F98617BED10479D2965A836FD");
        using var reader = new StringReader(Encoding.UTF8.GetString(dict));
        var chars = new List<string> { "" };
        while (reader.ReadLine() is string line) chars.Add(line);
        chars.Add(" ");
        alphabet = chars.ToArray();
        using var options = new SessionOptions { IntraOpNumThreads = 2 };
        detector = new(Read("det/det.onnx", "D7FE3EA74652890722C0F4D02458B7261D9F5AE6C92904D05707C9EB155C7924"), options);
        try { recognizer = new(Read("rec/rec.onnx", "BF66820F48FA99F779974C4DF78E5274A9D8E0458C4137E8C5357E40E2C3FAF2"), options); }
        catch { detector.Dispose(); throw; }
    }

    public static bool Matches(string text, IEnumerable<string> positive, IEnumerable<string> excluded)
    {
        bool Hit(string word) => !string.IsNullOrWhiteSpace(word) && text.Contains(word, StringComparison.Ordinal);
        return !excluded.Any(Hit) && positive.Any(Hit);
    }

    public IReadOnlyList<OcrLine> Read(FrameSnapshot frame, Rect roi, CancellationToken token = default)
    {
        var area = frame.Content;
        if (roi.X < 0 || roi.Y < 0 || roi.Width < 1 || roi.Height < 1 || roi.Width > area.Width - roi.X ||
            roi.Height > area.Height - roi.Y || (long)roi.Width * roi.Height * 2 > (long)area.Width * area.Height)
            throw new ArgumentOutOfRangeException(nameof(roi));
        token.ThrowIfCancellationRequested();
        var bytes = new byte[checked(roi.Width * roi.Height * 4)];
        for (int i = 0; i < roi.Height; i++)
            frame.Bgra.Span.Slice((area.Top + roi.Y + i) * frame.Stride + (area.Left + roi.X) * 4, roi.Width * 4)
                .CopyTo(bytes.AsSpan(i * roi.Width * 4));
        using var bgra = Mat.FromPixelData(roi.Height, roi.Width, MatType.CV_8UC4, bytes);
        using var bgr = new Mat();
        Cv2.CvtColor(bgra, bgr, ColorConversionCodes.BGRA2BGR);
        double scale = Math.Min(1, 960.0 / Math.Max(roi.Width, roi.Height));
        int Size32(int n) => Math.Max(1, (int)Math.Round(n * scale / 32)) * 32;
        int w = Size32(roi.Width), h = Size32(roi.Height);
        var scores = Infer(detector, bgr, w, h, w, true, out var shape);
        if (shape is not [1, 1, _, _] || shape[2] != h || shape[3] != w) throw new InvalidDataException("Unexpected detector shape");
        byte[] mask = new byte[w * h];
        for (int i = 0; i < mask.Length; i++) if (scores[i] >= 0.3f) mask[i] = 255;
        using var binary = Mat.FromPixelData(h, w, MatType.CV_8UC1, mask);
        var contours = Cv2.FindContoursAsArray(binary, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        var lines = new List<OcrLine>();
        foreach (var box in contours.Select(c => Cv2.BoundingRect(c)).Where(r => r.Width >= 3 && r.Height >= 3)
            .OrderByDescending(r => r.Width * r.Height).Take(32))
        {
            token.ThrowIfCancellationRequested();
            double pad = 1.5 * box.Width * box.Height / (2 * (box.Width + box.Height));
            int left = Math.Max(0, (int)((box.X - pad) * roi.Width / w));
            int top = Math.Max(0, (int)((box.Y - pad) * roi.Height / h));
            int right = Math.Min(roi.Width, (int)Math.Ceiling((box.Right + pad) * roi.Width / w));
            int bottom = Math.Min(roi.Height, (int)Math.Ceiling((box.Bottom + pad) * roi.Height / h));
            using var crop = new Mat(bgr, new Rect(left, top, right - left, bottom - top));
            int width = (int)Math.Ceiling(48.0 * crop.Width / crop.Height);
            if (width > 1280) continue;
            var output = Infer(recognizer, crop, width, 48, Math.Max(320, width), false, out var dims);
            if (dims is not [1, _, _] || dims[2] != alphabet.Length) throw new InvalidDataException("OCR dictionary mismatch");
            var text = new StringBuilder();
            int last = 0, count = 0;
            double sum = 0;
            for (int i = 0; i < output.Length; i += alphabet.Length)
            {
                int best = 0;
                for (int j = 1; j < alphabet.Length; j++) if (output[i + j] > output[i + best]) best = j;
                if (best != 0 && best != last)
                {
                    text.Append(alphabet[best]);
                    sum += output[i + best];
                    count++;
                }
                last = best;
            }
            if (count > 0) lines.Add(new(text.ToString(), sum / count, new(roi.X + left, roi.Y + top, crop.Width, crop.Height)));
        }
        return lines.OrderBy(l => l.Bounds.Y).ThenBy(l => l.Bounds.X).ToArray();
    }

    private static float[] Infer(InferenceSession session, Mat source, int width, int height, int stride, bool detect, out long[] shape)
    {
        using var resized = new Mat();
        Cv2.Resize(source, resized, new Size(width, height));
        var data = new float[stride * height * 3];
        ReadOnlySpan<float> means = [0.485f, 0.456f, 0.406f], std = [0.229f, 0.224f, 0.225f];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            var p = resized.At<Vec3b>(y, x);
            for (int c = 0; c < 3; c++)
            {
                float v = p[c] / 255f;
                data[(c * height + y) * stride + x] = detect ? (v - means[c]) / std[c] : 2 * v - 1;
            }
        }
        using var tensor = OrtValue.CreateTensorValueFromMemory(data, [1, 3, height, stride]);
        using var options = new RunOptions();
        using var outputs = session.Run(options, new Dictionary<string, OrtValue> { [session.InputNames.Single()] = tensor }, session.OutputNames);
        var output = outputs.Single();
        shape = output.GetTensorTypeAndShape().Shape;
        return output.GetTensorDataAsSpan<float>().ToArray();
    }

    public void Dispose()
    {
        detector.Dispose();
        recognizer.Dispose();
    }
}
