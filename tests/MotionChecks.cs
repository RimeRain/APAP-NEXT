using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void MotionChecks()
    {
        var track = new MotionTrack();
        Check(track.Observe(new(0, 0), 0) == default, "one point has no velocity");
        track.Observe(new(.4, 0), 80);
        Check(track.Observe(new(40, 0), 80) == default && track.Observe(new(40, 0), 70) == default,
            "duplicate and late observations cannot advance the track");
        Check(track.Observe(new(1.5, 0), 300) == new PlanarMotion(5, 90, true),
            "eastward speed uses the full displacement interval");
        Check(track.Observe(new(1.5, -2), 700) == new PlanarMotion(5, 0, true), "north is zero");

        for (int i = 1; i < 5; ++i)
            Check(track.Observe(new(1.5 + (i % 2 == 0 ? .3 : -.3), -2), 700 + i * 100).Course == null,
                "jitter cannot inherit a course");
        Check(track.Observe(new(1.5, -2), 1200) == new PlanarMotion(0, null, false),
            "oscillation is not travel");
        track.Observe(new(1.5, -2), 1600);
        Check(track.Observe(new(11.5, -2), 1650) == default && track.Observe(new(1.5, -2), 1700) == default,
            "a single jump and its return have no course even after a pause");
        Check(track.Observe(null, 1800) == default && track.Observe(new(3, 0), 1900) == default,
            "a missing measurement breaks the baseline");
        Check(track.Observe(new(5, 0), 5000) == default &&
            track.Observe(new(3, 0), 5500) == new PlanarMotion(4, 270, true), "restart after long gap");
        track.Reset();
        Check(track.Observe(new(0, 0), 0) == default &&
            track.Observe(new(0, 2), 500) == new PlanarMotion(4, 180, true), "reset also releases the clock");
    }
}
