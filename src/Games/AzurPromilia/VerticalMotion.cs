namespace Apap.Games.AzurPromilia;

/// <summary>Count only scheduled flight input. A missing observation cannot prolong a held key.</summary>
public sealed class VerticalMotion
{
    private long? _sent;
    private int _pulse;
    private int _remaining;
    public bool Pending => _remaining > 0;
    public bool Ascending { get; private set; }

    public void Start(double seconds)
    {
        if (Pending || !double.IsFinite(seconds) || Math.Abs(seconds) is <= 0 or > 30)
            throw new ArgumentOutOfRangeException(nameof(seconds));
        Ascending = seconds > 0;
        _remaining = Math.Max(1, (int)Math.Round(Math.Abs(seconds) * 1000));
        _sent = null;
    }

    // Pulses expire on the input thread, even if capture or recognition fails.
    public int Pulse(long now)
    {
        if (_sent.HasValue)
            _remaining -= (int)Math.Clamp(now - _sent.Value, 0, _pulse);
        _pulse = Math.Min(300, _remaining);
        _sent = now;
        return _pulse;
    }

    public void Interrupt() => _sent = null;
}
