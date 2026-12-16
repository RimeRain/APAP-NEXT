using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace ApapNext.Windows;

public sealed class WgcCapturer : IDisposable
{
    private static readonly Guid GraphicsCaptureItemGuid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid DxgiDeviceGuid = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
    private static readonly Guid D3D11Texture2DGuid = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");

    [ComImport]
    [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        IntPtr CreateForWindow([In] IntPtr window, [In] ref Guid iid);
    }

    [ComImport]
    [Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDirect3DDxgiInterfaceAccess
    {
        IntPtr GetInterface([In] ref Guid iid);
    }

    [DllImport("d3d11.dll", EntryPoint = "CreateDirect3D11DeviceFromDXGIDevice", PreserveSig = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int RoGetActivationFactory(
        [MarshalAs(UnmanagedType.HString)] string activatableClassId,
        [In] ref Guid iid,
        out IntPtr factory);

    private IntPtr _attachedHwnd;
    private ID3D11Device? _d3dDevice;
    private IDirect3DDevice? _winrtDevice;
    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private SizeInt32 _lastSize;
    private ID3D11Texture2D? _staging;
    private int _stagingW;
    private int _stagingH;
    private bool _initFailed;

    public bool IsSupported
    {
        get
        {
            try { return GraphicsCaptureSession.IsSupported(); }
            catch { return false; }
        }
    }

    public bool TryCapture(IntPtr hwnd, int clientWidth, int clientHeight, out byte[]? bgraBuffer, out int outW, out int outH)
    {
        bgraBuffer = null;
        outW = 0;
        outH = 0;
        if (hwnd == IntPtr.Zero || clientWidth <= 0 || clientHeight <= 0)
            return false;

        if (_initFailed && _attachedHwnd == hwnd)
            return false;

        try
        {
            if (_attachedHwnd != hwnd || _framePool is null || _session is null)
            {
                ResetSession();
                if (!InitForWindow(hwnd))
                {
                    _attachedHwnd = hwnd;
                    _initFailed = true;
                    return false;
                }
                _attachedHwnd = hwnd;
                _initFailed = false;
            }

            var frame = _framePool!.TryGetNextFrame();
            if (frame is null)
                return false;

            // Drain any newer queued frame in the 2-slot pool to minimize capture latency
            while (true)
            {
                var newer = _framePool.TryGetNextFrame();
                if (newer is null) break;
                frame.Dispose();
                frame = newer;
            }

            using var latestFrame = frame;
            var contentSize = latestFrame.ContentSize;
            if (contentSize.Width <= 0 || contentSize.Height <= 0)
                return false;

            if (contentSize.Width != _lastSize.Width || contentSize.Height != _lastSize.Height)
            {
                _lastSize = contentSize;
                _framePool.Recreate(_winrtDevice!, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _lastSize);
            }

            var access = latestFrame.Surface.As<IDirect3DDxgiInterfaceAccess>();
            var texGuid = D3D11Texture2DGuid;
            var texPtr = access.GetInterface(ref texGuid);
            if (texPtr == IntPtr.Zero)
                return false;

            using var srcTex = new ID3D11Texture2D(texPtr);
            var desc = srcTex.Description;
            var w = Math.Min(clientWidth, (int)desc.Width);
            var h = Math.Min(clientHeight, (int)desc.Height);
            if (w <= 0 || h <= 0)
                return false;

            EnsureStaging((int)desc.Width, (int)desc.Height);
            _d3dDevice!.ImmediateContext.CopyResource(_staging!, srcTex);

            var mapped = _d3dDevice.ImmediateContext.Map(_staging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                var buf = new byte[w * h * 4];
                var rowBytes = w * 4;
                // Trim WGC title-bar/border top-left if WGC includes non-client border around client area
                var offsetX = Math.Max(0, ((int)desc.Width - w) / 2);
                var offsetY = Math.Max(0, (int)desc.Height - h);
                if (offsetX == 0 && (int)mapped.RowPitch == rowBytes)
                {
                    Marshal.Copy(mapped.DataPointer + offsetY * (int)mapped.RowPitch, buf, 0, h * rowBytes);
                }
                else
                {
                    for (var y = 0; y < h; y++)
                    {
                        var srcPtr = mapped.DataPointer + (offsetY + y) * (int)mapped.RowPitch + offsetX * 4;
                        Marshal.Copy(srcPtr, buf, y * rowBytes, rowBytes);
                    }
                }
                bgraBuffer = buf;
                outW = w;
                outH = h;
                return true;
            }
            finally
            {
                _d3dDevice.ImmediateContext.Unmap(_staging!, 0);
            }
        }
        catch
        {
            ResetSession();
            _attachedHwnd = hwnd;
            _initFailed = true;
            return false;
        }
    }

    private bool InitForWindow(IntPtr hwnd)
    {
        if (!IsSupported) return false;

        D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            new[] { FeatureLevel.Level_11_0, FeatureLevel.Level_10_0 },
            out _d3dDevice).CheckError();

        using var dxgiDev = _d3dDevice!.QueryInterface<IDXGIDevice>();
        var hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDev.NativePointer, out var winrtPtr);
        if (hr < 0 || winrtPtr == IntPtr.Zero) return false;

        try
        {
            _winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(winrtPtr);
        }
        finally
        {
            Marshal.Release(winrtPtr);
        }

        var interopGuid = typeof(IGraphicsCaptureItemInterop).GUID;
        hr = RoGetActivationFactory("Windows.Graphics.Capture.GraphicsCaptureItem", ref interopGuid, out var factoryPtr);
        if (hr < 0 || factoryPtr == IntPtr.Zero) return false;

        try
        {
            var interop = (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(factoryPtr);
            var itemGuid = GraphicsCaptureItemGuid;
            var itemPtr = interop.CreateForWindow(hwnd, ref itemGuid);
            if (itemPtr == IntPtr.Zero) return false;
            try
            {
                _item = MarshalInterface<GraphicsCaptureItem>.FromAbi(itemPtr);
            }
            finally
            {
                Marshal.Release(itemPtr);
            }
        }
        finally
        {
            Marshal.Release(factoryPtr);
        }

        _lastSize = _item!.Size;
        if (_lastSize.Width <= 0 || _lastSize.Height <= 0) return false;

        _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            _winrtDevice!,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,
            2,
            _lastSize);
        _session = _framePool.CreateCaptureSession(_item);
        try { _session.IsCursorCaptureEnabled = false; } catch { }
        _session.StartCapture();
        return true;
    }

    private void EnsureStaging(int w, int h)
    {
        if (_staging is not null && _stagingW == w && _stagingH == h)
            return;

        _staging?.Dispose();
        _staging = _d3dDevice!.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)w,
            Height = (uint)h,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read
        });
        _stagingW = w;
        _stagingH = h;
    }

    private void ResetSession()
    {
        _session?.Dispose();
        _session = null;
        _framePool?.Dispose();
        _framePool = null;
        _item = null;
        _staging?.Dispose();
        _staging = null;
        _stagingW = 0;
        _stagingH = 0;
        _winrtDevice = null;
        _d3dDevice?.Dispose();
        _d3dDevice = null;
    }

    public void Dispose() => ResetSession();
}
