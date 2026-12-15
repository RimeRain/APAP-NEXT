using System.Buffers;
using System.Runtime.InteropServices;
using Apap.Core;

namespace Apap.Windows;

internal interface ICapture : IDisposable
{
    // null means a static surface with no new present. An invalid surface must throw.
    Frame? Read(Client client, long sequence);
}

internal static class Capture
{
    public static ICapture Open(CaptureMode mode, Client client) => mode switch
    {
        CaptureMode.Wgc => new GraphicsCapture(client),
        CaptureMode.Dxgi => new DesktopDuplication(client),
        CaptureMode.PrintWindow => new WindowPrint(),
        CaptureMode.Gdi => new GdiCapture(),
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    // The GPU and GDI paths both copy once out of their native readback buffers.
    // The frame, decision thread and optional preview then share the same array.
    public static unsafe Frame Copy(nint source, int pitch, Client client, long sequence,
        long capturedMs, CaptureMode mode, int rotation = 0)
    {
        int width = client.Width;
        int height = client.Height;
        int stride = checked(width * 4);
        int length = checked(height * stride);
        byte[] pixels = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            if (rotation == 0 && pitch == stride) Marshal.Copy(source, pixels, 0, length);
            else
            {
                for (int y = 0; y < height; y++)
                {
                    var row = pixels.AsSpan(y * stride, stride);
                    if (rotation == 0)
                        new ReadOnlySpan<byte>((void*)(source + y * pitch), stride).CopyTo(row);
                    else RotateRow(row, source, pitch, height, y, rotation);
                }
            }
            var content = MeasureContent(pixels, width, height, stride);
            return new(client.Handle, sequence, capturedMs, width, height, stride, pixels, content, mode);
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(pixels);
            throw;
        }
    }

    // DXGI always exposes the unrotated texture even when the monitor is in portrait mode.
    private static unsafe void RotateRow(Span<byte> row, nint source, int pitch, int height, int y, int rotation)
    {
        var target = MemoryMarshal.Cast<byte, uint>(row);
        int w = target.Length;
        (int start, int delta) = rotation switch
        {
            90 => ((w - 1) * pitch + y * 4, -pitch),
            180 => ((height - 1 - y) * pitch + (w - 1) * 4, -4),
            270 => ((height - 1 - y) * 4, pitch),
            _ => throw new ArgumentOutOfRangeException(nameof(rotation))
        };
        for (int x = 0; x < w; x++) target[x] = *(uint*)(source + start + delta * x);
    }

    private static PixelRect MeasureContent(byte[] pixels, int width, int height, int stride)
    {
        // Ignore alpha. GDI often leaves it zero, even for perfectly valid scenes.
        bool Lit(int x, int y)
        {
            int i = y * stride + x * 4;
            return (pixels[i] | pixels[i + 1] | pixels[i + 2]) > 9;
        }

        int Border(bool vertical, bool reverse)
        {
            int size = vertical ? width : height;
            int cross = vertical ? height : width;
            int step = Math.Max(1, cross / 64);
            for (int d = 0; d < size / 3; d++)
            {
                int pos = reverse ? size - 1 - d : d;
                for (int i = step / 2; i < cross; i += step)
                    if (vertical ? Lit(pos, i) : Lit(i, pos)) return d;
            }
            return 0;
        }

        int stepX = Math.Max(1, width / 64), stepY = Math.Max(1, height / 36);
        for (int y = stepY / 2; y < height; y += stepY)
        {
            for (int x = stepX / 2; x < width; x += stepX)
            {
                if (!Lit(x, y)) continue;
                int left = Border(true, false), right = Border(true, true);
                int top = Border(false, false), bottom = Border(false, true);
                // Only symmetric dark bars count. Shadows and side panels are in-game pixels.
                if (Math.Abs(left - right) > 3) left = right = 0;
                if (Math.Abs(top - bottom) > 3) top = bottom = 0;
                return new(left, top, width - left - right, height - top - bottom);
            }
        }
        return default;
    }
}

internal sealed class GdiCapture : ICapture
{
    private nint _memory, _bitmap, _saved, _pixels;

    public Frame Read(Client client, long sequence) => ReadBitmap(client, sequence, false);

    public Frame ReadBitmap(Client client, long sequence, bool print)
    {
        if (!print && !client.Exposed()) throw new InvalidOperationException();
        if (_memory == 0) Create(client.Width, client.Height);
        if (print)
        {
            // Some windows return success without filling their bitmap.
            unsafe { new Span<byte>((void*)_pixels, checked(client.Width * client.Height * 4)).Clear(); }
            if (!PrintWindow(client.Handle, _memory, 1 | 2)) throw new InvalidOperationException();
        }
        else
        {
            nint dc = GetDC(client.Handle);
            if (dc == 0) throw new InvalidOperationException();
            try
            {
                if (!BitBlt(_memory, 0, 0, client.Width, client.Height, dc, 0, 0, 0x00CC0020))
                    throw new InvalidOperationException();
            }
            finally { _ = ReleaseDC(client.Handle, dc); }
        }
        GdiFlush();
        return Capture.Copy(_pixels, client.Width * 4, client, sequence, Environment.TickCount64,
            print ? CaptureMode.PrintWindow : CaptureMode.Gdi);
    }

    private void Create(int width, int height)
    {
        _memory = CreateCompatibleDC(0);
        if (_memory == 0) throw new InvalidOperationException();
        var header = new BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, Bits = 32 };
        _bitmap = CreateDIBSection(_memory, ref header, 0, out _pixels, 0, 0);
        if (_bitmap == 0 || _pixels == 0) throw new InvalidOperationException();
        _saved = SelectObject(_memory, _bitmap);
        if (_saved == 0 || _saved == -1) throw new InvalidOperationException();
    }

    public void Dispose()
    {
        if (_saved != 0 && _saved != -1) SelectObject(_memory, _saved);
        if (_bitmap != 0) DeleteObject(_bitmap);
        if (_memory != 0) DeleteDC(_memory);
        _saved = _bitmap = _memory = _pixels = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Size, Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageSize;
        public int XPixels, YPixels;
        public uint ColorsUsed, ColorsImportant;
    }

    [DllImport("user32")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("user32")] private static extern bool PrintWindow(nint hwnd, nint dest, uint flags);
    [DllImport("gdi32")] private static extern bool GdiFlush();
    [DllImport("gdi32")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info,
        uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32")] private static extern bool BitBlt(nint dest, int x, int y, int cx, int cy,
        nint src, int x1, int y1, uint rop);
    [DllImport("gdi32")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32")] private static extern bool DeleteDC(nint dc);
}

// PrintWindow calls into a foreign window synchronously. Keep at most one outstanding
// native call so a hung client cannot occupy the capture loop or accumulate workers.
internal sealed class WindowPrint : ICapture
{
    private static int _busy;
    private Task<Frame>? _pending;
    private long _started;

    public Frame? Read(Client client, long sequence)
    {
        Frame? ready = null;
        if (_pending is { } pending)
        {
            if (!pending.IsCompleted)
            {
                if (Environment.TickCount64 - _started > 700) throw new TimeoutException();
                return null;
            }
            _pending = null;
            ready = pending.GetAwaiter().GetResult();
        }
        if (Interlocked.Exchange(ref _busy, 1) != 0)
        {
            if (ready is not null) return ready;
            throw new InvalidOperationException();
        }
        _started = Environment.TickCount64;
        _pending = Task.Run(() =>
        {
            try
            {
                using var dpi = new WindowTarget.PhysicalPixels();
                using var capture = new GdiCapture();
                if (!WindowTarget.IsOriginal(client.Handle, client.ProcessId)) throw new InvalidOperationException();
                return capture.ReadBitmap(client, sequence, true);
            }
            finally { Volatile.Write(ref _busy, 0); }
        });
        return ready;
    }

    public void Dispose()
    {
        _pending?.ContinueWith(static task =>
        {
            if (task.IsCompletedSuccessfully) task.Result.Dispose();
            else _ = task.Exception;
        }, TaskScheduler.Default);
        _pending = null;
    }
}
