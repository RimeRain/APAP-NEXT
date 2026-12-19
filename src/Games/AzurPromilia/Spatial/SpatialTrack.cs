using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public readonly record struct AltitudeReading(double? Z, double? VerticalSpeed);

/// <summary>One writer per session. Uses accepted fixes only, never initiates image recognition.</summary>
public sealed class SpatialTrack(GameAssets assets)
{
    private readonly MotionTrack _motion = new();
    private long _sequence = -1, _capture;
    private SpatialFix? _last;

    /// <summary>Optional synchronous estimator. The first sample after a break has restart=true.
    /// Return null components when uncalibrated; never substitute the terrain for the rider.</summary>
    public Func<SpatialFix, bool, AltitudeReading>? Altimeter { get; set; }

    public void Reset()
    {
        _last = null;
        _motion.Reset();
    }

    public SpatialFix Measure(Frame frame, Scene scene, WorldPoint point, double score, RunContext run,
        ProgressView? observation = null, (int Speed, long At)? panel = null)
    {
        long now = frame.CapturedMs;
        if (_capture != frame.CaptureId || _last != null && (now < _last.CapturedMs || now - _last.CapturedMs > 1000))
            Reset();
        if (_sequence != frame.Sequence || _last == null)
        {
            var movement = _motion.Observe(point, now);
            var sample = new SpatialFix(assets.Atlas.Id, now, point, scene.HeadingDeg, scene.CameraDeg,
                scene.Mounted, scene.Flying, movement.HorizontalSpeed, movement.Course, movement.IsMoving,
                panel?.Speed, panel?.At, assets.Terrain?.Elevation(point));
            if (Altimeter is { } estimate)
            {
                var altitude = estimate(sample, _last == null);
                sample = sample with { Z = altitude.Z, VerticalSpeed = altitude.VerticalSpeed };
            }
            _last = sample;
            _capture = frame.CaptureId;
            _sequence = frame.Sequence;
        }
        run.Measure(_last, score, observation);
        return _last;
    }
}
