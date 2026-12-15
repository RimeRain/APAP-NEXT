using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using ApapNext.Core;

namespace ApapNext.Windows;

public enum MouseButton { Left, Right }

public sealed class InputSender
{
    private readonly WindowTarget _target;
    private readonly ConcurrentDictionary<ushort, byte> _heldKeys = new();
    private readonly ConcurrentDictionary<MouseButton, byte> _heldButtons = new();

    public InputSender(WindowTarget target) => _target = target;

    public void KeyDown(ushort vk, bool background = false)
    {
        _heldKeys[vk] = 1;
        if (background && _target.Handle != IntPtr.Zero)
        {
            _ = NativeMethods.PostMessageW(_target.Handle, NativeMethods.WM_KEYDOWN, (IntPtr)vk, IntPtr.Zero);
            return;
        }
        SendKeyEvent(vk, keyUp: false);
    }

    public void KeyUp(ushort vk, bool background = false)
    {
        _heldKeys.TryRemove(vk, out _);
        if (background && _target.Handle != IntPtr.Zero)
        {
            _ = NativeMethods.PostMessageW(_target.Handle, NativeMethods.WM_KEYUP, (IntPtr)vk, IntPtr.Zero);
            return;
        }
        SendKeyEvent(vk, keyUp: true);
    }

    public void ClickNormalized(double nx, double ny, MouseButton button = MouseButton.Left, bool background = false)
    {
        if (!_target.TryGetClientScreenRect(out var rect))
            return;

        if (background && _target.Handle != IntPtr.Zero)
        {
            var local = CoordinateMap.NormalizedToClient(nx, ny, rect.Width, rect.Height);
            var lParam = (IntPtr)((local.Y << 16) | (local.X & 0xFFFF));
            var (downMsg, upMsg, wParam) = button == MouseButton.Left
                ? (NativeMethods.WM_LBUTTONDOWN, NativeMethods.WM_LBUTTONUP, (IntPtr)NativeMethods.MK_LBUTTON)
                : (NativeMethods.WM_RBUTTONDOWN, NativeMethods.WM_RBUTTONUP, (IntPtr)NativeMethods.MK_RBUTTON);
            _ = NativeMethods.PostMessageW(_target.Handle, downMsg, wParam, lParam);
            Thread.Sleep(25);
            _ = NativeMethods.PostMessageW(_target.Handle, upMsg, IntPtr.Zero, lParam);
            return;
        }

        var screen = CoordinateMap.NormalizedToScreen(nx, ny, rect);
        MoveMouseAbsolute(screen.X, screen.Y);
        MouseDown(button);
        Thread.Sleep(25);
        MouseUp(button);
    }

    public void MouseDown(MouseButton button)
    {
        _heldButtons[button] = 1;
        var flag = button == MouseButton.Left ? NativeMethods.MOUSEEVENTF_LEFTDOWN : NativeMethods.MOUSEEVENTF_RIGHTDOWN;
        SendMouseFlag(flag);
    }

    public void MouseUp(MouseButton button)
    {
        _heldButtons.TryRemove(button, out _);
        var flag = button == MouseButton.Left ? NativeMethods.MOUSEEVENTF_LEFTUP : NativeMethods.MOUSEEVENTF_RIGHTUP;
        SendMouseFlag(flag);
    }

    public void MoveMouseRelative(int dx, int dy)
    {
        var inputs = new[]
        {
            new NativeMethods.INPUT
            {
                type = NativeMethods.INPUT_MOUSE,
                U = new NativeMethods.InputUnion
                {
                    mi = new NativeMethods.MOUSEINPUT { dx = dx, dy = dy, dwFlags = NativeMethods.MOUSEEVENTF_MOVE }
                }
            }
        };
        _ = NativeMethods.SendInput(1, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    public void ReleaseAllHeldInputs()
    {
        foreach (var vk in _heldKeys.Keys)
        {
            _heldKeys.TryRemove(vk, out _);
            SendKeyEvent(vk, keyUp: true);
            if (_target.Handle != IntPtr.Zero)
                _ = NativeMethods.PostMessageW(_target.Handle, NativeMethods.WM_KEYUP, (IntPtr)vk, IntPtr.Zero);
        }
        foreach (var btn in _heldButtons.Keys)
        {
            _heldButtons.TryRemove(btn, out _);
            var flag = btn == MouseButton.Left ? NativeMethods.MOUSEEVENTF_LEFTUP : NativeMethods.MOUSEEVENTF_RIGHTUP;
            SendMouseFlag(flag);
        }
    }

    private static void SendKeyEvent(ushort vk, bool keyUp)
    {
        var scan = (ushort)NativeMethods.MapVirtualKeyW(vk, 0);
        var flags = NativeMethods.KEYEVENTF_SCANCODE | (keyUp ? NativeMethods.KEYEVENTF_KEYUP : 0u);
        var inputs = new[]
        {
            new NativeMethods.INPUT
            {
                type = NativeMethods.INPUT_KEYBOARD,
                U = new NativeMethods.InputUnion
                {
                    ki = new NativeMethods.KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags }
                }
            }
        };
        // C1: Never abort or throw based on SendInput return value
        _ = NativeMethods.SendInput(1, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    private static void MoveMouseAbsolute(int screenX, int screenY)
    {
        var vx = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        var vy = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        var vw = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN));
        var vh = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN));
        var normX = (int)Math.Round(((screenX - vx) * 65535.0) / Math.Max(1, vw - 1));
        var normY = (int)Math.Round(((screenY - vy) * 65535.0) / Math.Max(1, vh - 1));
        var inputs = new[]
        {
            new NativeMethods.INPUT
            {
                type = NativeMethods.INPUT_MOUSE,
                U = new NativeMethods.InputUnion
                {
                    mi = new NativeMethods.MOUSEINPUT
                    {
                        dx = normX,
                        dy = normY,
                        dwFlags = NativeMethods.MOUSEEVENTF_MOVE | NativeMethods.MOUSEEVENTF_ABSOLUTE | NativeMethods.MOUSEEVENTF_VIRTUALDESK
                    }
                }
            }
        };
        _ = NativeMethods.SendInput(1, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    private static void SendMouseFlag(uint flag)
    {
        var inputs = new[]
        {
            new NativeMethods.INPUT
            {
                type = NativeMethods.INPUT_MOUSE,
                U = new NativeMethods.InputUnion
                {
                    mi = new NativeMethods.MOUSEINPUT { dwFlags = flag }
                }
            }
        };
        _ = NativeMethods.SendInput(1, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
    }
}

