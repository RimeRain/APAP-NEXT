using Apap.Core;

namespace Apap.Games.AzurPromilia.Farm;

/// <summary>
/// The keys the farm engine keeps down. The input thread releases any key after two seconds at
/// the latest, so a held key is re-armed on every step. If the engine stops, the keys follow.
/// </summary>
internal sealed class FarmKeys(IReadOnlyDictionary<string, string> bindings)
{
    private const int LeaseMs = 1200;
    private bool _forward, _sprint, _climb;
    private long _forwardAt;

    public bool Forward => _forward;
    public bool Climb => _climb;

    /// <summary>How long the forward key has been down. It reads as very long while the key is up.</summary>
    public long ForwardHeldMs(RunContext run) => _forward ? run.NowMs - _forwardAt : long.MaxValue;

    public void Refresh(RunContext run)
    {
        if (_forward) run.Send(new(InputKind.Hold, bindings["forward"], LeaseMs));
        if (_sprint) run.Send(new(InputKind.Hold, bindings["sprint"], LeaseMs));
        if (_climb) run.Send(new(InputKind.Hold, bindings["jump"], LeaseMs));
    }

    /// <summary>Forward keeps its lease. Sprint joins 100 ms after forward went down and leaves with it.</summary>
    public void Move(RunContext run, bool forward, bool sprint)
    {
        if (!forward)
        {
            Stop(run);
            return;
        }
        if (!_forward) (_forward, _forwardAt) = (true, run.NowMs);
        else if (sprint != _sprint)
        {
            if (!sprint) run.Send(new(InputKind.Release, bindings["sprint"]));
            _sprint = sprint && run.NowMs - _forwardAt >= 100;
        }
        Refresh(run);
    }

    public void SetClimb(RunContext run, bool climb)
    {
        if (climb == _climb) return;
        _climb = climb;
        run.Send(climb ? new(InputKind.Hold, bindings["jump"], LeaseMs) : new(InputKind.Release, bindings["jump"]));
    }

    /// <summary>Releases the climb, the sprint and then the forward key, in that order.</summary>
    public void Stop(RunContext run)
    {
        if (_climb) run.Send(new(InputKind.Release, bindings["jump"]));
        if (_sprint) run.Send(new(InputKind.Release, bindings["sprint"]));
        if (_forward) run.Send(new(InputKind.Release, bindings["forward"]));
        Forget();
    }

    /// <summary>Something else already released every key: drop the leases without sending again.</summary>
    public void Forget() => _forward = _sprint = _climb = false;
}
