using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

internal sealed class ArrowTemplates : IDisposable
{
    private const int Side = 25;
    private const int SearchRadius = 2;
    private readonly Mat _source;
    private readonly double _angle;
    private readonly record struct Block(int Offset, Vector256<byte> Mask, Vector256<byte> Color);
    private sealed record Pattern(Block[] Blocks, int Pixels);
    private sealed record Bank(double Scale, int Side, int Stride, Pattern[] Patterns, byte[] Patch);
    private Bank? _primary, _alternate;

    private ArrowTemplates(string file, double angle)
    {
        _source = Cv2.ImDecode(File.ReadAllBytes(file), ImreadModes.Unchanged);
        if (_source.Width != _source.Height || _source.Width is < Side or > 129 || _source.Width % 2 == 0 ||
            _source.Channels() != 4 || !double.IsFinite(angle))
        {
            _source.Dispose();
            throw new InvalidDataException("vision.arrowTemplate");
        }
        _angle = angle;
    }

    public static ArrowTemplates? Open(string? file, double angle)
    {
        if (file == null || !File.Exists(file)) return null;
        try
        {
            var arrows = new ArrowTemplates(file, angle);
            try
            {
                arrows._primary = arrows.Build(1);
                if (arrows._primary != null) return arrows;
                arrows.Dispose();
                return null;
            }
            catch { arrows.Dispose(); throw; }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OpenCVException or InvalidDataException)
        {
            return null;
        }
    }

    private Bank? Build(double scale, CancellationToken token = default)
    {
        int side = (int)Math.Ceiling(Side * scale) | 1;
        int width = side + 2 * SearchRadius;
        // A final block can read seven masked pixels beyond the copied row.
        int stride = (width + 7) * 4;
        var patterns = new Pattern[360 * 4];
        using var rotated = new Mat();
        for (int angle = 0; angle < 360; angle++)
        {
            for (int phase = 0; phase < 4; phase++)
            {
                token.ThrowIfCancellationRequested();
                // OpenCV uses counterclockwise degrees; screen bearings grow clockwise.
                int center = _source.Width / 2;
                double sourceScale = (_source.Width - 1d) / (Side - 1);
                using var rotation = Cv2.GetRotationMatrix2D(new(center, center), _angle - angle, scale / sourceScale);
                // Resizing a larger glyph changes which half-pixel phase lands on the capture grid.
                rotation.Set(0, 2, rotation.At<double>(0, 2) + side / 2 - center + (phase % 2) * .5);
                rotation.Set(1, 2, rotation.At<double>(1, 2) + side / 2 - center + (phase / 2) * .5);
                Cv2.WarpAffine(_source, rotated, rotation, new(side, side), InterpolationFlags.Linear);
                var pixels = rotated.AsSpan<Vec4b>();
                var blocks = new List<Block>();
                int count = 0;
                for (int y = 0; y < side; y++)
                for (int x = 0; x < side;)
                {
                    // Only opaque interior pixels can be compared independently of the map beneath them.
                    if (pixels[y * side + x].Item3 < 250) { x++; continue; }
                    int start = x;
                    var mask = Vector256<uint>.Zero;
                    var color = Vector256<uint>.Zero;
                    for (; x < Math.Min(start + 8, side); x++)
                    {
                        var p = pixels[y * side + x];
                        if (p.Item3 < 250) continue;
                        mask = mask.WithElement(x - start, 0x00ffffffu);
                        color = color.WithElement(x - start, (uint)(p.Item0 | p.Item1 << 8 | p.Item2 << 16));
                        count++;
                    }
                    blocks.Add(new(y * stride + start * 4, mask.AsByte(), color.AsByte()));
                }
                if (count < 8) return null;
                patterns[angle * 4 + phase] = new([.. blocks], count);
            }
        }
        return new(scale, side, stride, patterns, new byte[width * stride]);
    }

    public (double Angle, double Score)? Match(Frame frame, PixelRect mini, double scale, CancellationToken token, bool fixedHud = true)
    {
        token.ThrowIfCancellationRequested();
        var center = mini.Center;
        int margin = (int)Math.Ceiling(Side * scale / 2) + SearchRadius + 1;
        if (center.X < margin || center.Y < margin || center.X + margin >= frame.Width || center.Y + margin >= frame.Height) return null;
        // Keep the standard HUD bank resident while matching an adjusted minimap radius.
        var bank = _primary?.Scale == scale ? _primary : _alternate?.Scale == scale ? _alternate : null;
        if (bank == null) bank = Build(scale, token);
        if (bank == null) return null;
        if (fixedHud) _primary = bank;
        else if (bank != _primary) _alternate = bank;

        int width = bank.Side + 2 * SearchRadius;
        int left = center.X - bank.Side / 2 - SearchRadius, cropTop = center.Y - bank.Side / 2 - SearchRadius;
        for (int y = 0; y < width; y++)
            frame.Pixels.AsSpan((cropTop + y) * frame.Stride + left * 4, width * 4)
                .CopyTo(bank.Patch.AsSpan(y * bank.Stride));
        Span<double> scores = stackalloc double[360];
        int best = 0;
        for (int angle = 0; angle < scores.Length; angle++)
        {
            token.ThrowIfCancellationRequested();
            double top = 0;
            for (int phase = 0; phase < 4; phase++)
            {
                // Search in physical pixels; the four phases cover half-pixel alignment between integer offsets.
                var pattern = bank.Patterns[angle * 4 + phase];
                int error = Search(pattern, ref bank.Patch[0], bank.Stride,
                    2 * SearchRadius + 1 - phase % 2, 2 * SearchRadius + 1 - phase / 2);
                double score = 1 - error / (pattern.Pixels * 765d);
                if (score > top) top = score;
            }
            scores[angle] = top;
            if (top > scores[best] || angle == 0) best = angle;
        }
        double runner = 0;
        for (int i = 15; i <= 345; i++) runner = Math.Max(runner, scores[(best + i) % 360]);
        return scores[best] >= .90 && scores[best] - runner >= .005 ? (best, scores[best]) : null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> Diff(ref byte image, nuint offset, Vector256<byte> mask, Vector256<byte> color) =>
        Avx2.SumAbsoluteDifferences(Vector256.LoadUnsafe(ref image, offset) & mask, color).AsInt32();

    private static int Search(Pattern pattern, ref byte image, int stride, int nx, int ny)
    {
        if (!Avx2.IsSupported) return SearchScalar(pattern, ref image, stride, nx, ny);
        int best = int.MaxValue;
        for (int y = 0; y < ny; y++)
        {
            int x = 0;
            for (; x + 4 <= nx; x += 4)
            {
                var a = Vector256<int>.Zero;
                var b = Vector256<int>.Zero;
                var c = Vector256<int>.Zero;
                var d = Vector256<int>.Zero;
                ref byte row = ref Unsafe.Add(ref image, y * stride + x * 4);
                foreach (ref readonly var block in pattern.Blocks.AsSpan())
                {
                    ref byte pixel = ref Unsafe.Add(ref row, block.Offset);
                    a += Diff(ref pixel, 0, block.Mask, block.Color);
                    b += Diff(ref pixel, 4, block.Mask, block.Color);
                    c += Diff(ref pixel, 8, block.Mask, block.Color);
                    d += Diff(ref pixel, 12, block.Mask, block.Color);
                }
                best = Math.Min(best, Vector256.Sum(a));
                best = Math.Min(best, Vector256.Sum(b));
                best = Math.Min(best, Vector256.Sum(c));
                best = Math.Min(best, Vector256.Sum(d));
            }
            for (; x < nx; x++)
            {
                var error = Vector256<int>.Zero;
                ref byte row = ref Unsafe.Add(ref image, y * stride + x * 4);
                foreach (ref readonly var block in pattern.Blocks.AsSpan())
                    error += Diff(ref Unsafe.Add(ref row, block.Offset), 0, block.Mask, block.Color);
                best = Math.Min(best, Vector256.Sum(error));
            }
        }
        return best;
    }

    private static int SearchScalar(Pattern pattern, ref byte image, int stride, int nx, int ny)
    {
        int best = int.MaxValue;
        for (int y = 0; y < ny; y++)
        for (int x = 0; x < nx; x++)
        {
            int error = 0;
            ref byte row = ref Unsafe.Add(ref image, y * stride + x * 4);
            foreach (ref readonly var block in pattern.Blocks.AsSpan())
            for (int i = 0; i < 8; i++)
            {
                if (block.Mask.AsUInt32().GetElement(i) == 0) continue;
                uint color = block.Color.AsUInt32().GetElement(i);
                ref byte pixel = ref Unsafe.Add(ref row, block.Offset + i * 4);
                error += Math.Abs(pixel - (byte)color) + Math.Abs(Unsafe.Add(ref pixel, 1) - (byte)(color >> 8))
                    + Math.Abs(Unsafe.Add(ref pixel, 2) - (byte)(color >> 16));
            }
            best = Math.Min(best, error);
        }
        return best;
    }

    public void Dispose() => _source.Dispose();
}
