using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using ApapNext.Core;

namespace ApapNext.Windows;

public enum CaptureBackend { Wgc, DxgiDuplication, PrintWindow, BitBlt }

public sealed class WindowCapturer : IDisposable
{
    private readonly WindowTarget _target;
    private readonly FrameSlot _slot;
    private readonly WgcCapturer _wgc = new();
    private readonly DxgiDuplicator _dxgi = new();
    private CancellationTokenSource? _cts;
    private Thread? _thread;

    public CaptureBackend ActiveBackend { get; private set; } = CaptureBackend.Wgc;

    public WindowCapturer(WindowTarget target, FrameSlot slot)
    {
        _target = target;
        _slot = slot;
    }

    public bool CaptureOnce()
    {
        if (!_target.TryAttach() || !_target.TryGetClientScreenRect(out var rect))
            return false;

        // Primary path: Windows Graphics Capture (works for foreground and occluded windows)
        if (_wgc.TryCapture(_target.Handle, rect.Width, rect.Height, out var wgcBuf, out var wgcW, out var wgcH) && wgcBuf is not null)
        {
            ActiveBackend = CaptureBackend.Wgc;
            _slot.Publish(wgcW, wgcH, wgcBuf, Stopwatch.GetTimestamp());
            return true;
        }
        if (ActiveBackend == CaptureBackend.Wgc && _slot.Latest is not null)
            return true;

        // Secondary fast path: DXGI Desktop Duplication when foreground
        if (_target.IsForeground)
        {
            if (_dxgi.TryCaptureClient(rect, out var dxgiBuf, out var cursorOnlyNoChange))
            {
                if (dxgiBuf is not null)
                {
                    ActiveBackend = CaptureBackend.DxgiDuplication;
                    _slot.Publish(rect.Width, rect.Height, dxgiBuf, Stopwatch.GetTimestamp());
                    return true;
                }
            }
            else if (cursorOnlyNoChange && _slot.Latest is not null)
            {
                ActiveBackend = CaptureBackend.DxgiDuplication;
                return true;
            }
        }

        // Fallback path for occluded/background windows: PrintWindow -> BitBlt
        var hwnd = _target.Handle;
        var w = rect.Width;
        var h = rect.Height;
        var windowDc = NativeMethods.GetDC(hwnd);
        if (windowDc == IntPtr.Zero)
            return false;

        var memDc = IntPtr.Zero;
        var bmp = IntPtr.Zero;
        var prev = IntPtr.Zero;
        try
        {
            memDc = NativeMethods.CreateCompatibleDC(windowDc);
            bmp = NativeMethods.CreateCompatibleBitmap(windowDc, w, h);
            if (memDc == IntPtr.Zero || bmp == IntPtr.Zero)
                return false;

            prev = NativeMethods.SelectObject(memDc, bmp);
            var ok = NativeMethods.PrintWindow(hwnd, memDc, NativeMethods.PW_CLIENTONLY | NativeMethods.PW_RENDERFULLCONTENT);
            if (ok)
            {
                ActiveBackend = CaptureBackend.PrintWindow;
            }
            else
            {
                ok = NativeMethods.BitBlt(memDc, 0, 0, w, h, windowDc, 0, 0, NativeMethods.SRCCOPY);
                if (!ok) return false;
                ActiveBackend = CaptureBackend.BitBlt;
            }

            var buffer = new byte[w * h * 4];
            var bi = new NativeMethods.BITMAPINFO
            {
                bmiHeader = new NativeMethods.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                    biWidth = w,
                    biHeight = -h,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0
                }
            };

            if (NativeMethods.GetDIBits(memDc, bmp, 0, (uint)h, buffer, ref bi, NativeMethods.DIB_RGB_COLORS) == 0)
                return false;

            _slot.Publish(w, h, buffer, Stopwatch.GetTimestamp());
            return true;
        }
        finally
        {
            if (prev != IntPtr.Zero && memDc != IntPtr.Zero) NativeMethods.SelectObject(memDc, prev);
            if (bmp != IntPtr.Zero) NativeMethods.DeleteObject(bmp);
            if (memDc != IntPtr.Zero) NativeMethods.DeleteDC(memDc);
            NativeMethods.ReleaseDC(hwnd, windowDc);
        }
    }

    public void StartLoop(int targetFps = 30)
    {
        StopLoop();
        var intervalMs = Math.Max(5, 1000 / Math.Clamp(targetFps, 1, 120));
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _thread = new Thread(() =>
        {
            while (!token.IsCancellationRequested)
            {
                CaptureOnce();
                Thread.Sleep(intervalMs);
            }
        })
        {
            IsBackground = true,
            Name = "ApapNext.CaptureLoop"
        };
        _thread.Start();
    }

    public void StopLoop()
    {
        if (_cts is null) return;
        _cts.Cancel();
        _thread?.Join(500);
        _cts.Dispose();
        _cts = null;
        _thread = null;
    }

    public void Dispose()
    {
        StopLoop();
        _wgc.Dispose();
        _dxgi.Dispose();
    }
}
