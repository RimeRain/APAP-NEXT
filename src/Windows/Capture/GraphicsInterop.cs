using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace APAPNext.Windows.Capture;

internal static class GraphicsInterop
{
    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        nint CreateForWindow(nint hwnd, in Guid iid);
    }

    [DllImport("d3d11", PreserveSig = false)]
    private static extern void D3D11CreateDevice(nint adapter, int driver, nint software, uint flags,
        nint levels, uint count, uint sdk, out nint device, nint featureLevel, nint context);
    [DllImport("d3d11", PreserveSig = false)]
    private static extern void CreateDirect3D11DeviceFromDXGIDevice(nint dxgi, out nint device);

    public static GraphicsCaptureItem Item(nint handle)
    {
        var factory = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var ptr = factory.CreateForWindow(handle, new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760"));
        try { return MarshalInterface<GraphicsCaptureItem>.FromAbi(ptr); }
        finally { Marshal.Release(ptr); }
    }

    public static IDirect3DDevice Device()
    {
        D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, out var native, 0, 0);
        nint dxgi = 0, device = 0;
        try
        {
            var iid = new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(native, in iid, out dxgi));
            CreateDirect3D11DeviceFromDXGIDevice(dxgi, out device);
            return MarshalInterface<IDirect3DDevice>.FromAbi(device);
        }
        finally
        {
            if (device != 0) Marshal.Release(device);
            if (dxgi != 0) Marshal.Release(dxgi);
            Marshal.Release(native);
        }
    }
}
