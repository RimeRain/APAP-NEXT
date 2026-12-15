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
            var wasPanicDown = false;
            while (!token.IsCancellationRequested)
            {
                var isPanicDown = (NativeMethods.GetAsyncKeyState(_panicVirtualKey) & 0x8000) != 0;
                if (isPanicDown && !wasPanicDown)
                {
                    _input.ReleaseAllHeldInputs();
                    _onPanic();
                }
                wasPanicDown = isPanicDown;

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
        if (_cts is not null)
        {
            _cts.Cancel();
            _thread?.Join(300);
            _cts.Dispose();
            _cts = null;
            _thread = null;
        }
        _input.ReleaseAllHeldInputs();
    }

    public void Dispose() => Stop();
}
