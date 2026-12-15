using System;
using System.Runtime.InteropServices;
using ApapNext.Core;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace ApapNext.Windows;

internal sealed class DxgiDuplicator : IDisposable
{
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDXGIOutputDuplication? _duplication;
    private ID3D11Texture2D? _staging;
    private PixelRect _outputBounds;
    private int _outputIndex = -1;

    public bool TryCaptureClient(PixelRect clientScreenRect, out byte[]? bgraBuffer, out bool cursorOnlyNoChange)
    {
        bgraBuffer = null;
        cursorOnlyNoChange = false;

        if (!EnsureOutputForRect(clientScreenRect) || _device is null || _context is null || _duplication is null)
            return false;

        if (!CoordinateMap.TryIntersectRect(clientScreenRect, _outputBounds, out var hit))
            return false;

        // Only use DXGI when the full client area lies on this output; otherwise fall back cleanly
        if (hit.Width != clientScreenRect.Width || hit.Height != clientScreenRect.Height)
            return false;

        IDXGIResource? desktopResource = null;
        try
        {
            var res = _duplication.AcquireNextFrame(0, out var frameInfo, out desktopResource);
            if (res == Vortice.DXGI.ResultCode.WaitTimeout)
            {
                cursorOnlyNoChange = true;
                return false;
            }
            if (res.Failure)
            {
                Reset();
                return false;
            }

            // Spec (INCEPTION_REPORT 155): cursor-only updates (LastPresentTime == 0) are not screen updates
            if (frameInfo.LastPresentTime == 0 && frameInfo.AccumulatedFrames == 0)
            {
                cursorOnlyNoChange = true;
                return false;
            }

            using var tex = desktopResource?.QueryInterface<ID3D11Texture2D>();
            if (tex is null)
                return false;

            EnsureStaging((int)tex.Description.Width, (int)tex.Description.Height);
            if (_staging is null)
                return false;

            _context.CopyResource(_staging, tex);
            var mapped = _context.Map(_staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                var relX = hit.X - _outputBounds.X;
                var relY = hit.Y - _outputBounds.Y;
                var w = hit.Width;
                var h = hit.Height;
                var dstStride = w * 4;
                var buf = new byte[h * dstStride];

                for (var row = 0; row < h; row++)
                {
                    var srcPtr = IntPtr.Add(mapped.DataPointer, (int)((long)(relY + row) * mapped.RowPitch + relX * 4));
                    Marshal.Copy(srcPtr, buf, row * dstStride, dstStride);
                }

                bgraBuffer = buf;
                return true;
            }
            finally
            {
                _context.Unmap(_staging, 0);
            }
        }
        catch
        {
            Reset();
            return false;
        }
        finally
        {
            desktopResource?.Dispose();
            try { _duplication?.ReleaseFrame(); } catch { }
        }
    }

    private bool EnsureOutputForRect(PixelRect targetRect)
    {
        var centerX = targetRect.X + targetRect.Width / 2;
        var centerY = targetRect.Y + targetRect.Height / 2;

        if (_duplication is not null &&
            centerX >= _outputBounds.X && centerX < _outputBounds.X + _outputBounds.Width &&
            centerY >= _outputBounds.Y && centerY < _outputBounds.Y + _outputBounds.Height)
        {
            return true;
        }

        Reset();
        try
        {
            D3D11.D3D11CreateDevice(
                null,
                DriverType.Hardware,
                DeviceCreationFlags.BgraSupport,
                null!,
                out _device,
                out _context);

            if (_device is null) return false;

            using var dxgiDevice = _device.QueryInterface<IDXGIDevice>();
            using var adapter = dxgiDevice.GetAdapter();

            for (uint i = 0; adapter.EnumOutputs(i, out var output).Success; i++)
            {
                using (output)
                {
                    var bounds = output.Description.DesktopCoordinates;
                    var rect = new PixelRect(bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
                    if (centerX >= rect.X && centerX < rect.X + rect.Width &&
                        centerY >= rect.Y && centerY < rect.Y + rect.Height)
                    {
                        using var output1 = output.QueryInterface<IDXGIOutput1>();
                        _duplication = output1.DuplicateOutput(_device);
                        _outputBounds = rect;
                        _outputIndex = (int)i;
                        return true;
                    }
                }
            }
        }
        catch
        {
            Reset();
        }
        return false;
    }

    private void EnsureStaging(int width, int height)
    {
        if (_staging is not null && _staging.Description.Width == width && _staging.Description.Height == height)
            return;

        _staging?.Dispose();
        _staging = _device?.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None
        });
    }

    private void Reset()
    {
        _staging?.Dispose();
        _staging = null;
        _duplication?.Dispose();
        _duplication = null;
        _context?.Dispose();
        _context = null;
        _device?.Dispose();
        _device = null;
        _outputIndex = -1;
    }

    public void Dispose() => Reset();
}

