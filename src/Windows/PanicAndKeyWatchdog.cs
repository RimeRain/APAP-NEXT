using System;
using System.Threading;

namespace ApapNext.Windows;

public sealed class PanicAndKeyWatchdog : IDisposable
{
    private readonly InputSender _input;
    private readonly WindowTarget _target;
    private readonly int _panicVirtualKey;
    private readonly Action _onPanic;
    private readonly bool _releaseOnFocusLoss;
    private CancellationTokenSource? _cts;
    private Thread? _thread;

    public PanicAndKeyWatchdog(
        InputSender input,
        WindowTarget target,
        Action onPanic,
        int panicVirtualKey = 0x7B, // VK_F12
        bool releaseOnFocusLoss = true)
    {
        _input = input;
        _target = target;
        _onPanic = onPanic;
        _panicVirtualKey = panicVirtualKey;
        _releaseOnFocusLoss = releaseOnFocusLoss;
    }

    public void Start()
    {
        Stop();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _thread = new Thread(() =>
        {
            var wasForeground = _target.IsForeground;
            var wasPanicDown = (NativeMethods.GetAsyncKeyState(_panicVirtualKey) & 0x8000) != 0;
            while (!token.IsCancellationRequested)
            {
                var keyState = NativeMethods.GetAsyncKeyState(_panicVirtualKey);
                var isPanicDown = (keyState & 0x8000) != 0 || (keyState & 0x0001) != 0;
                if (isPanicDown && !wasPanicDown)
                {
                    _input.ReleaseAllHeldInputs();
                    ThreadPool.QueueUserWorkItem(_ => _onPanic());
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

                Thread.Sleep(15);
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
