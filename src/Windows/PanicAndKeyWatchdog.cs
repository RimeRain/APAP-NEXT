using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace ApapNext.Windows;

public sealed class PanicAndKeyWatchdog : IDisposable
{
    private const int HotKeyId = 0x4150;
    private readonly InputSender _input;
    private readonly WindowTarget _target;
    private readonly int _panicVirtualKey;
    private readonly Action _onPanic;
    private readonly bool _releaseOnFocusLoss;
    private CancellationTokenSource? _cts;
    private Thread? _thread;
    private int _triggered;

    public bool HookInstalled { get; private set; }
    public bool HotKeyRegistered { get; private set; }

    public PanicAndKeyWatchdog(
        InputSender input,
        WindowTarget target,
        Action onPanic,
        int panicVirtualKey = 0x7B,
        bool releaseOnFocusLoss = true)
    {
        _input = input;
        _target = target;
        _onPanic = onPanic;
        _panicVirtualKey = panicVirtualKey;
        _releaseOnFocusLoss = releaseOnFocusLoss;
    }

    private void FirePanicOnce()
    {
        if (Interlocked.Exchange(ref _triggered, 1) != 0)
            return;
        _input.ReleaseAllHeldInputs();
        ThreadPool.QueueUserWorkItem(_ => _onPanic());
    }

    public void Start()
    {
        Stop();
        Interlocked.Exchange(ref _triggered, 0);
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        _thread = new Thread(() =>
        {
            IntPtr hookHandle = IntPtr.Zero;
            NativeMethods.LowLevelKeyboardProc? hookProc = null;
            bool registeredHotKey = false;
            try
            {
                hookProc = (nCode, wParam, lParam) =>
                {
                    if (nCode >= 0)
                    {
                        var msg = (int)wParam;
                        if (msg == NativeMethods.WmKeyDown || msg == NativeMethods.WmSysKeyDown)
                        {
                            var kb = Marshal.PtrToStructure<NativeMethods.KbdLlHookStruct>(lParam);
                            if ((int)kb.vkCode == _panicVirtualKey)
                                FirePanicOnce();
                        }
                    }
                    return NativeMethods.CallNextHookEx(hookHandle, nCode, wParam, lParam);
                };

                var hMod = NativeMethods.GetModuleHandleW(null);
                hookHandle = NativeMethods.SetWindowsHookExW(NativeMethods.WhKeyboardLl, hookProc, hMod, 0);
                HookInstalled = hookHandle != IntPtr.Zero;

                registeredHotKey = NativeMethods.RegisterHotKey(IntPtr.Zero, HotKeyId, NativeMethods.ModNoRepeat, (uint)_panicVirtualKey);
                HotKeyRegistered = registeredHotKey;

                var wasForeground = _target.IsForeground;
                var wasPanicDown = (NativeMethods.GetAsyncKeyState(_panicVirtualKey) & 0x8000) != 0;

                while (!token.IsCancellationRequested && Volatile.Read(ref _triggered) == 0)
                {
                    while (NativeMethods.PeekMessageW(out var msg, IntPtr.Zero, 0, 0, NativeMethods.PmRemove))
                    {
                        if (msg.message == NativeMethods.WmHotKey && (int)msg.wParam == HotKeyId)
                        {
                            FirePanicOnce();
                            break;
                        }
                        NativeMethods.TranslateMessage(ref msg);
                        NativeMethods.DispatchMessageW(ref msg);
                    }

                    if (Volatile.Read(ref _triggered) != 0)
                        break;

                    var keyState = NativeMethods.GetAsyncKeyState(_panicVirtualKey);
                    var isPanicDown = (keyState & 0x8000) != 0 || (keyState & 0x0001) != 0;
                    if (isPanicDown && !wasPanicDown)
                    {
                        FirePanicOnce();
                        break;
                    }
                    wasPanicDown = (keyState & 0x8000) != 0;

                    if (_releaseOnFocusLoss)
                    {
                        var isForeground = _target.IsForeground;
                        if (wasForeground && !isForeground)
                            _input.ReleaseAllHeldInputs();
                        wasForeground = isForeground;
                    }

                    Thread.Sleep(10);
                }
            }
            finally
            {
                if (registeredHotKey)
                    NativeMethods.UnregisterHotKey(IntPtr.Zero, HotKeyId);
                if (hookHandle != IntPtr.Zero)
                    NativeMethods.UnhookWindowsHookEx(hookHandle);
                GC.KeepAlive(hookProc);
                HookInstalled = false;
                HotKeyRegistered = false;
            }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.Highest,
            Name = "ApapNext.PanicWatchdog"
        };
        _thread.Start();
    }

    public void Stop()
    {
        var cts = Interlocked.Exchange(ref _cts, null);
        var thread = Interlocked.Exchange(ref _thread, null);
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            if (thread is not null && thread.ManagedThreadId != Environment.CurrentManagedThreadId)
                thread.Join(300);
            try { cts.Dispose(); } catch { }
        }
        _input.ReleaseAllHeldInputs();
    }

    public void Dispose() => Stop();
}
