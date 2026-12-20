namespace Apap.Plugins.DailyChests;

/// <summary>One timestamp per visible popup, including digit dropouts and staggered essence.</summary>
public sealed class ChestRewardTracker(long gapMs = 600)
{
    private long? _first, _absent;
    private long _sequence = -1, _captured = -1;
    private RewardEvidence _last = new();

    public void Reset()
    {
        _first = null;
        ChangeSource();
    }

    public void ChangeSource()
    {
        _absent = null;
        _sequence = _captured = -1;
        _last = new();
    }

    public RewardEvidence Observe(long sequence, long capturedMs, bool currency, int? amount, bool essence)
    {
        if (sequence > 0 && sequence <= _sequence || capturedMs <= _captured) return _last;
        (_sequence, _captured) = (sequence, capturedMs);
        if (!currency && !essence)
        {
            _absent ??= capturedMs;
            if (capturedMs - _absent >= gapMs) _first = null;
            return _last = new();
        }
        _absent = null;
        _first ??= capturedMs;
        bool money = currency && amount > 0;
        if (!money && !essence) return _last = new();
        var kind = money ? (essence ? RewardKind.Both : RewardKind.Yuni) : RewardKind.Essence;
        return _last = new(kind, money ? amount : null, essence ? 1 : 0, _first, money ? "digit_bank_native" : "hud_native");
    }
}
