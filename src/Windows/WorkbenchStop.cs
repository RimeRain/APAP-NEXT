using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Apap.Windows;

// Observe the edge even while another window owns focus. Switching back with F10
// held must not turn a key press in another application into a stop request.
public static class WorkbenchStop
{
    public static Task WatchAsync(nint window, Action<bool> stop, CancellationToken cancel) =>
        Task.Factory.StartNew(() => Watch(window, stop, cancel), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static void Watch(nint window, Action<bool> stop, CancellationToken cancel)
    {
        Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
        const int f10 = 0x79, keyboardLL = 13;
        bool[] held = [GetAsyncKeyState(f10) < 0, GetAsyncKeyState(f10 + 1) < 0];
        var presses = new Queue<bool>();
        nint Observe(int code, nuint message, nint data)
        {
            if (code == 0 && Marshal.ReadInt32(data) is 0x79 or 0x7a)
            {
                int index = Marshal.ReadInt32(data) - f10;
                bool down = message is 0x100 or 0x104; // WM_KEYDOWN / WM_SYSKEYDOWN
                if (down && !held[index] && window != 0 && WindowTarget.GetForegroundWindow() == window) presses.Enqueue(index == 1);
                held[index] = down;
            }
            return CallNextHookEx(0, code, message, data);
        }

        KeyboardHook callback = Observe;
        nint hook = SetWindowsHookExW(keyboardLL, callback, GetModuleHandleW(null), 0);
        if (hook == 0) throw new Win32Exception();
        try
        {
            nint handle = cancel.WaitHandle.SafeWaitHandle.DangerousGetHandle();
            while (!cancel.IsCancellationRequested)
            {
                // QS_ALLINPUT | MWMO_INPUTAVAILABLE. The hook is delivered on this
                // thread by the message pump. Return to Windows before any RPC.
                uint wake = MsgWaitForMultipleObjectsEx(1, ref handle, uint.MaxValue, 0x04FF, 4);
                if (wake == 0) break;
                if (wake == uint.MaxValue) throw new Win32Exception();
                PeekMessageW(out _, 0, 0, 0, 1);
                while (!cancel.IsCancellationRequested && presses.TryDequeue(out var feedback)) stop(feedback);
            }
        }
        finally
        {
            UnhookWindowsHookEx(hook);
            GC.KeepAlive(callback);
        }
    }

    private delegate nint KeyboardHook(int code, nuint message, nint data);
    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public WindowTarget.Point Point;
        public uint Private;
    }

    [DllImport("user32")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
    [DllImport("user32", SetLastError = true)] private static extern nint SetWindowsHookExW(int id, KeyboardHook callback, nint module, uint thread);
    [DllImport("user32")] private static extern nint CallNextHookEx(nint hook, int code, nuint message, nint data);
    [DllImport("user32")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32")] private static extern bool PeekMessageW(out Message message, nint window, uint first, uint last, uint flags);
    [DllImport("user32", SetLastError = true)] private static extern uint MsgWaitForMultipleObjectsEx(
        uint count, ref nint handles, uint milliseconds, uint wakeMask, uint flags);
}
