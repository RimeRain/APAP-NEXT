using System.Runtime.InteropServices;

namespace APAPNext.Windows;

// Read-only raw mouse deltas. The host filters by game foreground before consuming.
public static class RelativeMouse
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Device { public ushort Page, Usage; public uint Flags; public nint Target; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Header { public uint Type, Size; public nint Device, Param; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Packet { public Header Header; public uint Flags, Buttons, RawButtons; public int X, Y; public uint Extra; }
    [DllImport("user32", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(ref Device device, uint count, uint size);
    [DllImport("user32")]
    private static extern uint GetRawInputData(nint handle, uint command, out Packet data, ref uint size, uint headerSize);

    public static bool Register(nint target)
    {
        var device = new Device { Page = 1, Usage = 2, Flags = target == 0 ? 1u : 0x100u, Target = target };
        return RegisterRawInputDevices(ref device, 1, (uint)Marshal.SizeOf<Device>());
    }

    public static int? Read(nint handle)
    {
        uint size = (uint)Marshal.SizeOf<Packet>();
        var read = GetRawInputData(handle, 0x10000003, out var data, ref size, (uint)Marshal.SizeOf<Header>());
        return read == size && data.Header.Type == 0 && (data.Flags & 1) == 0 ? data.X : null;
    }
}
