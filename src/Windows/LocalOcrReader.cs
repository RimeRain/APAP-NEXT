using System;
using System.Runtime.InteropServices.WindowsRuntime;
using ApapNext.Core;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace ApapNext.Windows;

public sealed class LocalOcrReader
{
    private readonly OcrEngine? _engine;

    public bool IsReady => _engine is not null;

    public LocalOcrReader(string preferredLanguageTag = "zh-Hans-CN")
    {
        try
        {
            var lang = new Language(preferredLanguageTag);
            _engine = OcrEngine.IsLanguageSupported(lang)
                ? OcrEngine.TryCreateFromLanguage(lang)
                : OcrEngine.TryCreateFromUserProfileLanguages();
        }
        catch
        {
            // C8: Missing OCR language pack must never block startup
            _engine = null;
        }
    }

    public string? ReadText(FramePacket? frame, PixelRect? roi = null)
    {
        if (_engine is null || frame is null || frame.Width <= 0 || frame.Height <= 0)
            return null;

        var rect = roi ?? new PixelRect(0, 0, frame.Width, frame.Height);
        var x0 = Math.Clamp(rect.X, 0, frame.Width);
        var y0 = Math.Clamp(rect.Y, 0, frame.Height);
        var w = Math.Clamp(rect.Width, 0, frame.Width - x0);
        var h = Math.Clamp(rect.Height, 0, frame.Height - y0);
        if (w <= 2 || h <= 2)
            return null;

        var crop = ExtractCropBgra(frame, x0, y0, w, h);
        try
        {
            using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(
                crop.AsBuffer(),
                BitmapPixelFormat.Bgra8,
                w,
                h,
                BitmapAlphaMode.Premultiplied);
            var result = _engine.RecognizeAsync(bitmap).AsTask().GetAwaiter().GetResult();
            var text = result?.Text?.Trim();
            return string.IsNullOrEmpty(text) ? null : text;
        }
        catch
        {
            return null;
        }
    }

    private static byte[] ExtractCropBgra(FramePacket frame, int x0, int y0, int w, int h)
    {
        if (x0 == 0 && y0 == 0 && w == frame.Width && h == frame.Height)
            return frame.BgraBuffer;

        var dst = new byte[w * h * 4];
        var srcStride = frame.Width * 4;
        var dstStride = w * 4;
        for (var row = 0; row < h; row++)
        {
            var srcOffset = (y0 + row) * srcStride + x0 * 4;
            if (srcOffset + dstStride <= frame.BgraBuffer.Length)
                Buffer.BlockCopy(frame.BgraBuffer, srcOffset, dst, row * dstStride, dstStride);
        }
        return dst;
    }
}
