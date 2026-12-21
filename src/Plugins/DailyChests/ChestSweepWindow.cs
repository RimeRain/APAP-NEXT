using Apap.Games.AzurPromilia;

namespace Apap.Plugins.DailyChests;

// One stationary or ascending observation window. The handoff accepts only fresh captures before calling Add.
internal sealed class ChestSweepWindow
{
    public const int IntervalMs = 100;
    private const int BatchFrames = 3;
    private bool Complete => Confirmed || Frames >= (Hits == 0 ? BatchFrames : 2 * BatchFrames);
    public int Frames { get; private set; }
    public int Hits { get; private set; }
    public ChestDetectionBox? Best { get; private set; }
    public double? BestHeading { get; private set; }
    private double? _initialHeading;
    private bool _consistent;

    public bool Drifted(double? heading, double tolerance) => _initialHeading is { } start &&
        heading is { } current && Math.Abs(Geometry.Turn(start, current)) > tolerance;

    public bool Confirmed => Hits >= 3 || Hits == 2 && _consistent;
    public bool ConfirmedEarly => Hits >= 2 && _consistent;

    public bool Add(ChestDetectionBox? box, double? heading = null, double maxDx = 0.04, double maxDy = 0.04)
    {
        _initialHeading ??= heading;
        if (Complete) return true;
        Frames++;
        if (box != null)
        {
            Hits++;
            if (Best is { } prior &&
                Math.Abs(prior.CenterX - box.CenterX) <= maxDx &&
                Math.Abs(prior.CenterY - box.CenterY) <= maxDy)
                _consistent = true;
            if (Best == null || box.Confidence > Best.Confidence) (Best, BestHeading) = (box, heading);
        }
        return Complete;
    }

    public void Reset()
    {
        Frames = Hits = 0;
        Best = null;
        _initialHeading = BestHeading = null;
        _consistent = false;
    }
}
