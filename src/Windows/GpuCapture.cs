using System.Diagnostics;
using System.Runtime.InteropServices;
using Apap.Core;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using WinRT;
using global::Windows.Graphics.Capture;
using global::Windows.Graphics.DirectX;
using global::Windows.Graphics.DirectX.Direct3D11;

namespace Apap.Windows;

internal sealed class Readback : IDisposable
{
    public ID3D11Device Device { get; }
    private readonly ID3D11DeviceContext _context;
    private readonly ID3D11Texture2D _staging;
    private readonly int _width, _height;

    public Readback(int width, int height, IDXGIAdapter? adapter = null)
    {
        _width = width;
        _height = height;
        var driver = adapter == null ? DriverType.Hardware : DriverType.Unknown;
        D3D11.D3D11CreateDevice(adapter, driver, DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0,
             FeatureLevel.Level_9_3, FeatureLevel.Level_9_2, FeatureLevel.Level_9_1],
            out ID3D11Device device, out ID3D11DeviceContext context).CheckError();
        Device = device;
        _context = context;
        try
        {
            _staging = Device.CreateTexture2D(new Texture2DDescription(
                Format.B8G8R8A8_UNorm, (uint)width, (uint)height, 1, 1,
                BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
        }
        catch
        {
            context.Dispose();
            device.Dispose();
            throw;
        }
    }

    // WGC and duplication report compositor QPC time. Preserve the original age in
    // the same monotonic time domain as the GDI channels. Missing clocks are optional.
    public static long PresentedAt(TimeSpan qpc)
    {
        long now = Environment.TickCount64;
        if (qpc <= TimeSpan.Zero) return now;
        long age = (Stopwatch.GetElapsedTime(0) - qpc).Ticks / TimeSpan.TicksPerMillisecond;
        return age > 0 && age < now ? now - age : now;
    }

    public Frame Read(ID3D11Texture2D source, Pixel offset, Client client,
        long sequence, long stamp, CaptureMode mode, int rotation = 0)
    {
        var desc = source.Description;
        if (offset.X < 0 || offset.Y < 0 || offset.X + _width > desc.Width ||
            offset.Y + _height > desc.Height || desc.Format != Format.B8G8R8A8_UNorm)
            throw new InvalidOperationException();

        var box = new Box(offset.X, offset.Y, 0, offset.X + _width, offset.Y + _height, 1);
        _context.CopySubresourceRegion(_staging, 0, 0, 0, 0, source, 0, box);
        var mapped = _context.Map(_staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            return Capture.Copy(mapped.DataPointer, (int)mapped.RowPitch,
                client, sequence, stamp, mode, rotation);
        }
        finally { _context.Unmap(_staging, 0); }
    }

    public void Dispose()
    {
        _staging.Dispose();
        _context.Dispose();
        Device.Dispose();
    }
}

internal sealed class GraphicsCapture : ICapture
{
    private const DirectXPixelFormat Format = DirectXPixelFormat.B8G8R8A8UIntNormalized;
    private readonly Readback _readback;
    private readonly IDirect3DDevice _winRt;
    private readonly GraphicsCaptureItem _item;
    private readonly Direct3D11CaptureFramePool _pool;
    private readonly GraphicsCaptureSession _session;
    private global::Windows.Graphics.SizeInt32 _size;
    private volatile bool _closed;

    public GraphicsCapture(Client client)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) || !GraphicsCaptureSession.IsSupported())
            throw new PlatformNotSupportedException();
        _readback = new Readback(client.Width, client.Height);
        try
        {
            using var dxgi = _readback.Device.QueryInterface<IDXGIDevice>();
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out nint ptr));
            try { _winRt = MarshalInterface<IDirect3DDevice>.FromAbi(ptr); }
            finally { Marshal.Release(ptr); }

            var iid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            nint target = GraphicsCaptureItem.As<CaptureItemInterop>().CreateForWindow(client.Handle, ref iid);
            try { _item = GraphicsCaptureItem.FromAbi(target); }
            finally { Marshal.Release(target); }

            _item.Closed += OnClosed;
            _size = _item.Size;
            _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_winRt, Format, 2, _size);
            _session = _pool.CreateCaptureSession(_item);
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                _session.IsCursorCaptureEnabled = false;
            _session.StartCapture();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void OnClosed(GraphicsCaptureItem sender, object args) => _closed = true;

    public Frame? Read(Client client, long sequence)
    {
        if (_closed) throw new InvalidOperationException();
        using (var first = _pool.TryGetNextFrame())
        {
            if (first is null)
            {
                _readback.Device.DeviceRemovedReason.CheckError();
                return null;
            }
            // A second surface may already contain a more recent picture.
            using var second = _pool.TryGetNextFrame();
            var frame = second ?? first;
            var size = frame.ContentSize;
            if (size.Width == 0 || size.Height == 0) return null;
            if (size.Width == _size.Width && size.Height == _size.Height)
            {
                var inset = WindowTarget.WindowInset(client, size.Width, size.Height);
                Guid iid = typeof(ID3D11Texture2D).GUID;
                using var surface = frame.Surface;
                using var texture = new ID3D11Texture2D(surface.As<DxgiAccess>().GetInterface(ref iid));
                return _readback.Read(texture, inset, client, sequence,
                    Readback.PresentedAt(frame.SystemRelativeTime), CaptureMode.Wgc);
            }
            _size = size;
        }
        // Release both checked-out surfaces before resizing the pool.
        _pool.Recreate(_winRt, Format, 2, _size);
        return null;
    }

    public void Dispose()
    {
        using (_readback)
        using (_winRt)
        using (_pool)
        using (_session)
        {
            if (_item != null) _item.Closed -= OnClosed;
        }
    }

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface CaptureItemInterop
    {
        nint CreateForWindow(nint hwnd, [In] ref Guid iid);
    }

    [ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface DxgiAccess
    {
        nint GetInterface([In] ref Guid iid);
    }

    [DllImport("d3d11")] private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgi, out nint device);
}

internal sealed class DesktopDuplication : ICapture
{
    private readonly Readback _readback;
    private readonly IDXGIOutputDuplication _source;
    private readonly Vortice.RawRect _bounds;
    private readonly int _rotation;

    public DesktopDuplication(Client client)
    {
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint i = 0; factory.EnumAdapters1(i, out var adapter).Success; i++)
        {
            using (adapter)
            {
                for (uint index = 0; adapter.EnumOutputs(index, out var output).Success; index++)
                {
                    using (output)
                    {
                        var display = output.Description;
                        if (display.Monitor != client.Monitor) continue;
                        _bounds = display.DesktopCoordinates;
                        _rotation = display.Rotation switch
                        {
                            ModeRotation.Rotate90 => 90,
                            ModeRotation.Rotate180 => 180,
                            ModeRotation.Rotate270 => 270,
                            _ => 0
                        };
                        using var desktop = output.QueryInterface<IDXGIOutput1>();
                        _readback = _rotation is 90 or 270
                            ? new(client.Height, client.Width, adapter)
                            : new(client.Width, client.Height, adapter);
                        try { _source = desktop.DuplicateOutput(_readback.Device); }
                        catch
                        {
                            _readback.Dispose();
                            throw;
                        }
                        return;
                    }
                }
            }
        }
        throw new InvalidOperationException();
    }

    public Frame? Read(Client client, long sequence)
    {
        if (!client.Exposed()) throw new InvalidOperationException();
        var result = _source.AcquireNextFrame(0, out var info, out var resource);
        if (result == Vortice.DXGI.ResultCode.WaitTimeout) return null;
        result.CheckError();
        Frame? captured = null;
        try
        {
            using (resource)
            {
                if (info.LastPresentTime == 0) return null; // Pointer-only notification.
                var stamp = Readback.PresentedAt(Stopwatch.GetElapsedTime(0, info.LastPresentTime));
                using var texture = resource.QueryInterface<ID3D11Texture2D>();
                int x = client.X - _bounds.Left;
                int y = client.Y - _bounds.Top;
                int right = _bounds.Right - client.X - client.Width;
                int bottom = _bounds.Bottom - client.Y - client.Height;
                var offset = _rotation switch
                {
                    90 => new Pixel(y, right),
                    180 => new Pixel(right, bottom),
                    270 => new Pixel(bottom, x),
                    _ => new Pixel(x, y)
                };
                captured = _readback.Read(texture, offset, client, sequence, stamp, CaptureMode.Dxgi, _rotation);
            }
        }
        finally
        {
            var released = _source.ReleaseFrame();
            if (released.Failure) captured?.Dispose();
            released.CheckError();
        }
        return captured;
    }

    public void Dispose()
    {
        _source.Dispose();
        _readback.Dispose();
    }
}
