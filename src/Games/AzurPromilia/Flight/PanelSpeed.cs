namespace APAPNext.Games.AzurPromilia.Flight;

// A single water leg has no displacement calibration. Only the panel ratio is
// observable. All times are seconds on the same monotonic clock.
public sealed class PanelSpeed(int reference)
{
    private double watermark = double.NegativeInfinity, effective, accepted;
    private int? value;
    private (double At, double Ratio)? pending;

    public int? At(double now) => now >= effective && now < accepted + 15 ? value : null;

    public bool Observe(int sample, double captured, double now)
    {
        if (sample is < 300 or > 2500 || !double.IsFinite(captured) || !double.IsFinite(now) ||
            captured < 0 || captured <= watermark || now < effective || now - captured is < 0 or > .75)
            return false;
        watermark = captured;
        double ratio = (double)sample / reference;
        if (ratio is < .4 or > 1.6)
        {
            pending = null;
            return false;
        }
        double previous = (double)(At(now) ?? reference) / reference;
        if (Math.Abs(ratio / previous - 1) > .15)
        {
            var prior = pending;
            pending = (captured, ratio);
            if (prior == null || captured - prior.Value.At is < .2 or > 31 ||
                Math.Abs(ratio / prior.Value.Ratio - 1) > .05) return false;
        }
        pending = null;
        value = sample;
        accepted = captured;
        effective = now;
        return true;
    }
}
