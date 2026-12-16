using System.Diagnostics;
using System.Runtime.InteropServices;
using APAPNext.Core.Vision;

namespace APAPNext.Windows;

public sealed record GameWindow(nint Handle, uint Pid)
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Point { public int X, Y; }

    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32")] private static extern bool GetClientRect(nint hwnd, out Rect rect);
    [DllImport("user32")] private static extern bool ClientToScreen(nint hwnd, ref Point point);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out Rect rect, int size);
    [DllImport("user32")] private static extern nint SetThreadDpiAwarenessContext(nint context);

    public static GameWindow? Find(string processName)
    {
        GameWindow? result = null;
        foreach (var process in Process.GetProcessesByName(processName))
        {
            using (process)
            {
                var game = new GameWindow(process.MainWindowHandle, (uint)process.Id);
                if (!game.Alive) continue;
                if (game.Foreground) return game;
                result ??= game;
            }
        }
        return result;
    }

    public bool Alive => Handle != 0 && GetWindowThreadProcessId(Handle, out var pid) != 0 && pid == Pid;
    public bool Minimized => IsIconic(Handle);
    public bool Foreground => Alive && !Minimized && GetForegroundWindow() == Handle;
    // A single handoff from our own window. Never steal focus from an unrelated app.
    public bool RequestForegroundFromHost()
    {
        if (!Alive || Minimized) return false;
        var active = GetForegroundWindow();
        if (active == Handle) return true;
        return active != 0 && GetWindowThreadProcessId(active, out var owner) != 0 &&
            owner == Environment.ProcessId && SetForegroundWindow(Handle);
    }

    [DllImport("user32")] private static extern int GetSystemMetrics(int index);

    internal static (int Left, int Top, int Width, int Height) VirtualDesktop()
    {
        var old = SetThreadDpiAwarenessContext(-4);
        try { return (GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79)); }
        finally { SetThreadDpiAwarenessContext(old); }
    }

    public Viewport ClientArea => Geometry().Area;

    internal (Point Origin, Viewport Area) Geometry()
    {
        var old = SetThreadDpiAwarenessContext(-4);
        try
        {
            var point = new Point();
            if (!Alive || !GetClientRect(Handle, out var client) || !ClientToScreen(Handle, ref point) ||
                DwmGetWindowAttribute(Handle, 9, out var frame, Marshal.SizeOf<Rect>()) != 0)
                throw new InvalidOperationException("无法读取窗口客户区");
            return (new Point { X = frame.Left, Y = frame.Top },
                new Viewport(Math.Max(0, point.X - frame.Left), Math.Max(0, point.Y - frame.Top), client.Right, client.Bottom));
        }
        finally { SetThreadDpiAwarenessContext(old); }
    }
}
