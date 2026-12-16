using APAPNext.Core.Vision;

namespace APAPNext.Games.AzurPromilia.Flight;

public static class FlightPixelDetector
{
    public static FlightPosture Detect(FrameSnapshot frame)
    {
        var a = frame.Content;
        return Detect(frame.Bgra.Span[(a.Top * frame.Stride + a.Left * 4)..], a.Width, a.Height, frame.Stride, 4);
    }

    public static FlightPosture Detect(ReadOnlySpan<byte> pixels, int width, int height, int stride, int channels)
    {
        if (channels is not (3 or 4) || width < 320 || height < 180 || stride < (long)width * channels ||
            (height - 1L) * stride + (long)width * channels > pixels.Length) return FlightPosture.Unknown;

        bool Pill(ReadOnlySpan<byte> data, int left, int top, int right, int bottom)
        {
            int x0 = (int)Math.Round(left * (width / 1920d)), x1 = (int)Math.Round(right * (width / 1920d));
            int y0 = (int)Math.Round(top * (height / 1080d)), y1 = (int)Math.Round(bottom * (height / 1080d));
            int white = 0, dark = 0, size = (x1 - x0) * (y1 - y0);
            for (int y = y0; y < y1; y++)
            {
                var row = data[(y * stride)..];
                for (int i = x0 * channels; i < x1 * channels; i += channels)
                {
                    int min = Math.Min(row[i], Math.Min(row[i + 1], row[i + 2]));
                    int max = Math.Max(row[i], Math.Max(row[i + 1], row[i + 2]));
                    if (min >= 200 && max - min <= 30) white++;
                    if (max <= 155) dark++;
                }
            }
            return (double)white / size is >= .45 and <= .88 && (double)dark / size is >= .08 and <= .40;
        }

        return Pill(pixels, 1792, 603, 1859, 624) && Pill(pixels, 1836, 639, 1861, 662)
            ? FlightPosture.Airborne : FlightPosture.Ground;
    }
}
