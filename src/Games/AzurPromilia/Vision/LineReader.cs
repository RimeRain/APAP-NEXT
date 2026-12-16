using System.Text;
using Apap.Core;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

/// <summary>Optional local DB detector and CTC recognizer. The Windows reader remains available per crop.</summary>
internal sealed class LineReader : IDisposable
{
    private readonly InferenceSession detector, recognizer;
    private readonly RunOptions run = new();
    private readonly string[] alphabet;
    private readonly OcrFiles files;
    private bool disabled;

    private LineReader(string detection, string recognition, string[] keys, OcrFiles files)
    {
        alphabet = keys;
        this.files = files;
        using var options = new SessionOptions { IntraOpNumThreads = 2, InterOpNumThreads = 1 };
        detector = new InferenceSession(detection, options);
        try { recognizer = new InferenceSession(recognition, options); }
        catch
        {
            detector.Dispose();
            run.Dispose();
            throw;
        }
    }

    public static LineReader? Open(string? modelRoot, ScreenRules rules, string? bundledModelRoot = null)
    {
        if (rules.Ocr is not { } spec) return null;
        if (TryOpen(modelRoot, rules.Locale, spec) is { } local) return local;
        bundledModelRoot ??= Path.Combine(AppContext.BaseDirectory, "content", "games", GameLibrary.GameId, "models");
        return TryOpen(bundledModelRoot, rules.Locale, spec);
    }

    private static LineReader? TryOpen(string? modelRoot, string locale, OcrFiles spec)
    {
        if (string.IsNullOrWhiteSpace(modelRoot)) return null;
        var dir = Path.Combine(modelRoot, locale);
        string? Local(string? name) => name is not null && Path.GetFileName(name) == name ? Path.Combine(dir, name) : null;
        string? det = Local(spec.Detection), rec = Local(spec.Recognition), dictionary = Local(spec.Alphabet);
        if (!File.Exists(det) || !File.Exists(rec) || !File.Exists(dictionary)) return null;

        try
        {
            var chars = File.ReadAllLines(dictionary, Encoding.UTF8);
            string[] labels = spec.Space && !chars.Contains(" ") ? ["", .. chars, " "] : ["", .. chars];
            return new LineReader(det, rec, labels, spec);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OnnxRuntimeException
                                   or DllNotFoundException or TypeInitializationException)
        {
            return null;
        }
    }

    public IReadOnlyList<TextHit>? Read(Mat pixels, PixelRect bounds, CancellationToken token)
    {
        if (disabled) return null;
        try
        {
            using var roi = pixels.Crop(bounds);
            var lines = Detect(roi);
            List<TextHit> results = [];
            foreach (var rect in lines)
            {
                token.ThrowIfCancellationRequested();
                using var crop = new Mat(roi, rect);
                var (text, score) = Recognize(crop);
                if (score < .5 || text.Length == 0) continue;
                results.Add(new TextHit(text, new(bounds.X + rect.X, bounds.Y + rect.Y, rect.Width, rect.Height), score));
            }
            return results;
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or InvalidDataException or OpenCVException)
        {
            disabled = true;
            return null;
        }
    }

    private static (int Width, int Height) InputSize(InferenceSession session, int width, int height)
    {
        var dims = session.InputMetadata.Values.First().Dimensions;
        if (dims.Length != 4 || dims[1] != 3 || dims[2] > 4096 || dims[3] > 4096)
            throw new InvalidDataException("vision.modelShape");
        return (dims[3] > 0 ? dims[3] : width, dims[2] > 0 ? dims[2] : height);
    }

    private static unsafe OrtValue Encode(Mat bgra, int width, int height, bool isLine)
    {
        int active = isLine ? Math.Clamp((int)Math.Ceiling(bgra.Width * (double)height / bgra.Height), 1, width) : width;
        using var image = new Mat();
        Cv2.Resize(bgra, image, new Size(active, height));
        var tensor = OrtValue.CreateAllocatedTensorValue(OrtAllocator.DefaultInstance,
            TensorElementType.Float, [1, 3, height, width]);
        var data = tensor.GetTensorMutableDataAsSpan<float>();
        if (active < width) data.Clear();
        int plane = width * height;
        for (int y = 0; y < height; y++)
        {
            byte* row = (byte*)image.Ptr(y);
            for (int x = 0; x < active; x++)
            {
                int i = width * y + x, p = x * 4;
                if (isLine)
                {
                    data[i] = row[p] / 127.5f - 1;
                    data[i + plane] = row[p + 1] / 127.5f - 1;
                    data[i + 2 * plane] = row[p + 2] / 127.5f - 1;
                }
                else
                {
                    data[i] = (row[p] / 255f - .485f) / .229f;
                    data[i + plane] = (row[p + 1] / 255f - .456f) / .224f;
                    data[i + 2 * plane] = (row[p + 2] / 255f - .406f) / .225f;
                }
            }
        }
        GC.KeepAlive(image);
        return tensor;
    }

    private List<Rect> Detect(Mat roi)
    {
        double f = Math.Min(1, Math.Clamp(files.DetectionSide, 320, 2048) / (double)Math.Max(roi.Width, roi.Height));
        int Size32(int n) => Math.Max(1, (int)Math.Round(n * f / 32)) * 32;
        var (w, h) = InputSize(detector, Size32(roi.Width), Size32(roi.Height));
        using var input = Encode(roi, w, h, false);
        using var outputs = detector.Run(run, detector.InputNames, [input], detector.OutputNames);
        var output = outputs.First();
        var shape = output.GetTensorTypeAndShape().Shape;
        if (shape.Length < 3 || shape[^2] <= 0 || shape[^1] <= 0)
            throw new InvalidDataException("vision.detShape");
        int height = (int)shape[^2], width = (int)shape[^1];
        var probabilities = output.GetTensorDataAsSpan<float>();
        var data = new byte[width * height];
        for (int i = 0; i < data.Length; i++) data[i] = probabilities[i] >= .29f ? (byte)255 : (byte)0;
        using var mask = Mat.FromPixelData(height, width, MatType.CV_8UC1, data);
        Cv2.FindContours(mask, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);

        List<Rect> boxes = [];
        double sx = (double)roi.Width / width, sy = (double)roi.Height / height;
        foreach (var contour in contours)
        {
            Rect r = Cv2.BoundingRect(contour);
            if (r.Width < 3 || r.Height < 3 || r.Height > 3 * r.Width) continue;
            double margin = .42 * r.Height;
            int left = Math.Max(0, (int)Math.Floor((r.X - margin) * sx));
            int right = Math.Min(roi.Width, (int)Math.Ceiling((r.Right + margin) * sx));
            int top = Math.Max(0, (int)Math.Floor((r.Y - margin) * sy));
            int bottom = Math.Min(roi.Height, (int)Math.Ceiling((r.Bottom + margin) * sy));
            boxes.Add(new Rect(left, top, right - left, bottom - top));
        }
        return boxes;
    }

    private (string, double) Recognize(Mat crop)
    {
        var (width, height) = InputSize(recognizer, Math.Clamp(files.Width, 32, 1280), Math.Clamp(files.Height, 16, 96));
        using var input = Encode(crop, width, height, true);
        using var outputs = recognizer.Run(run, recognizer.InputNames, [input], recognizer.OutputNames);
        var result = outputs.First();
        var shape = result.GetTensorTypeAndShape().Shape;
        if (shape.Length != 3 || shape[^1] != alphabet.Length) throw new InvalidDataException("vision.alphabet");
        var values = result.GetTensorDataAsSpan<float>();
        StringBuilder line = new();
        int last = -1, count = 0;
        double confidence = 0;
        for (int t = 0; t < shape[1]; t++)
        {
            var row = values.Slice(t * alphabet.Length, alphabet.Length);
            int index = 0;
            for (int i = 1; i < row.Length; i++)
                if (row[i] > row[index]) index = i;
            if (index != 0 && index != last)
            {
                line.Append(alphabet[index]);
                confidence += row[index];
                count++;
            }
            last = index;
        }
        return (line.ToString(), count > 0 ? confidence / count : 0);
    }

    public void Dispose()
    {
        run.Dispose();
        recognizer.Dispose();
        detector.Dispose();
    }
}
