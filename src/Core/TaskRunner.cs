using System;
using System.Threading;

namespace ApapNext.Core;

public enum RunState { Idle, Running, Paused, Stopping }

public readonly record struct TaskStepResult(bool MadeProgress, string? StuckKey = null, bool Completed = false);

public sealed class TaskRunner : IDisposable
{
    private readonly object _stateGate = new();
    private CancellationTokenSource? _cts;
    private Thread? _worker;
    private volatile bool _paused;

    public RunState State { get; private set; } = RunState.Idle;
    public RecoveryLadder Recovery { get; } = new();
    public RingBlackbox Blackbox { get; } = new();

    public void Start(
        Func<CancellationToken, TaskStepResult> stepFunc,
        Action<RecoveryLevel, string>? onRecover = null,
        int tickIntervalMs = 50)
    {
        Stop();
        var interval = Math.Max(10, tickIntervalMs);
        lock (_stateGate)
        {
            _paused = false;
            State = RunState.Running;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _worker = new Thread(() =>
            {
                try
                {
                    while (!token.IsCancellationRequested)
                    {
                        if (_paused)
                        {
                            Thread.Sleep(50);
                            continue;
                        }

                        var res = stepFunc(token);
                        if (res.Completed)
                            break;

                        if (res.MadeProgress)
                        {
                            Recovery.NotifyProgress();
                            Blackbox.Record("Progress", "Verified progress; recovery reset.");
                        }
                        else if (!string.IsNullOrEmpty(res.StuckKey))
                        {
                            var level = Recovery.Escalate(res.StuckKey);
                            Blackbox.Record("Recovery", $"{res.StuckKey} -> {level}");
                            onRecover?.Invoke(level, res.StuckKey);
                        }

                        Thread.Sleep(interval);
                    }
                }
                finally
                {
                    lock (_stateGate)
                    {
                        State = RunState.Idle;
                    }
                }
            })
            {
                IsBackground = true,
                Name = "ApapNext.TaskRunner"
            };
            _worker.Start();
        }
    }

    public void Pause()
    {
        lock (_stateGate)
        {
            if (State != RunState.Running) return;
            _paused = true;
            State = RunState.Paused;
        }
    }

    public void Resume()
    {
        lock (_stateGate)
        {
            if (State != RunState.Paused) return;
            _paused = false;
            State = RunState.Running;
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        Thread? worker;
        lock (_stateGate)
        {
            cts = _cts;
            worker = _worker;
            _cts = null;
            _worker = null;
            _paused = false;
            if (State != RunState.Idle)
                State = RunState.Stopping;
        }

        if (cts is not null)
        {
            cts.Cancel();
            worker?.Join(500);
            cts.Dispose();
        }

        lock (_stateGate)
        {
            State = RunState.Idle;
        }
    }

    public void Dispose() => Stop();
}
