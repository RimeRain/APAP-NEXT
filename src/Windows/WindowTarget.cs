using System;
using ApapNext.Core;

namespace ApapNext.Windows;

public sealed class WindowTarget
{
    public IntPtr Handle { get; private set; }
    public string WindowTitle { get; }
    public string? ClassName { get; }

    public WindowTarget(string windowTitle, string? className = null)
    {
        WindowTitle = windowTitle;
        ClassName = className;
    }

    public bool TryAttach()
    {
        if (Handle != IntPtr.Zero && NativeMethods.IsWindow(Handle))
            return true;
        Handle = NativeMethods.FindWindowW(ClassName, WindowTitle);
        return Handle != IntPtr.Zero;
    }

    public bool IsForeground => Handle != IntPtr.Zero && NativeMethods.GetForegroundWindow() == Handle;

    public bool TryBringToForeground()
    {
        if (!TryAttach()) return false;
        if (NativeMethods.IsIconic(Handle))
            NativeMethods.ShowWindow(Handle, NativeMethods.SW_RESTORE);
        return NativeMethods.SetForegroundWindow(Handle);
    }

    public bool TryGetClientScreenRect(out PixelRect rect)
    {
        rect = default;
        if (Handle == IntPtr.Zero || !NativeMethods.IsWindow(Handle))
            return false;
        if (!NativeMethods.GetClientRect(Handle, out var cr))
            return false;
        var w = cr.Right - cr.Left;
        var h = cr.Bottom - cr.Top;
        if (w <= 0 || h <= 0)
            return false;
        var origin = new NativeMethods.POINT { X = 0, Y = 0 };
        if (!NativeMethods.ClientToScreen(Handle, ref origin))
            return false;
        rect = new PixelRect(origin.X, origin.Y, w, h);
        return true;
    }
}
