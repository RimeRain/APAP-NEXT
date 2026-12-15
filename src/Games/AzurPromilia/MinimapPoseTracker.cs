using System;

namespace ApapNext.Games.AzurPromilia;

public sealed record PoseObservation(
    double WorldX,
    double WorldZ,
    double MatchScore,
    long TimestampMs);

public sealed record PoseTrackingDecision(
    bool Accepted,
    double WorldX,
    double WorldZ,
    double SearchRadiusMeters,
    int ConsecutiveMismatches,
    bool NeedsBigMapRelocalization);

public sealed class MinimapPoseTracker
{
    private readonly double _baseRadiusMeters;
    private readonly double _maxRadiusMeters;
    private readonly double _minScore;
    private readonly double _maxSpeedMps;
    private readonly int _relocalizeThreshold;

    private bool _hasAnchor;
    private double _lastX;
    private double _lastZ;
    private long _lastTsMs;
    private int _consecutiveMismatches;

    public double CurrentSearchRadiusMeters { get; private set; }
    public bool HasAnchor => _hasAnchor;

    public MinimapPoseTracker(
        double baseRadiusMeters = 24.0,
        double maxRadiusMeters = 96.0,
        double minScore = 0.65,
        double maxSpeedMps = 35.0,
        int relocalizeThreshold = 4)
    {
        _baseRadiusMeters = Math.Max(4.0, baseRadiusMeters);
        _maxRadiusMeters = Math.Max(_baseRadiusMeters, maxRadiusMeters);
        _minScore = minScore;
        _maxSpeedMps = Math.Max(5.0, maxSpeedMps);
        _relocalizeThreshold = Math.Max(2, relocalizeThreshold);
        CurrentSearchRadiusMeters = _baseRadiusMeters;
    }

    public void SetBigMapAnchor(double worldX, double worldZ, long timestampMs)
    {
        _hasAnchor = true;
        _lastX = worldX;
        _lastZ = worldZ;
        _lastTsMs = timestampMs;
        _consecutiveMismatches = 0;
        CurrentSearchRadiusMeters = _baseRadiusMeters;
    }

    public PoseTrackingDecision Update(PoseObservation obs)
    {
        if (!_hasAnchor)
        {
            if (obs.MatchScore >= _minScore)
            {
                SetBigMapAnchor(obs.WorldX, obs.WorldZ, obs.TimestampMs);
                return new PoseTrackingDecision(true, _lastX, _lastZ, CurrentSearchRadiusMeters, 0, false);
            }
            _consecutiveMismatches++;
            return new PoseTrackingDecision(false, 0, 0, _maxRadiusMeters, _consecutiveMismatches, true);
        }

        var dtSec = Math.Max(0.05, (obs.TimestampMs - _lastTsMs) / 1000.0);
        var stepDist = double.Hypot(obs.WorldX - _lastX, obs.WorldZ - _lastZ);
        var maxPlausibleJump = Math.Max(_baseRadiusMeters, _maxSpeedMps * dtSec);

        var scoreOk = obs.MatchScore >= _minScore;
        var jumpOk = stepDist <= maxPlausibleJump;

        if (scoreOk && jumpOk)
        {
            _lastX = obs.WorldX;
            _lastZ = obs.WorldZ;
            _lastTsMs = obs.TimestampMs;
            _consecutiveMismatches = 0;
            CurrentSearchRadiusMeters = _baseRadiusMeters;
            return new PoseTrackingDecision(true, _lastX, _lastZ, CurrentSearchRadiusMeters, 0, false);
        }

        _consecutiveMismatches++;
        CurrentSearchRadiusMeters = Math.Min(_maxRadiusMeters, _baseRadiusMeters * (1.0 + 0.5 * _consecutiveMismatches));
        var needBigMap = _consecutiveMismatches >= _relocalizeThreshold;
        return new PoseTrackingDecision(false, _lastX, _lastZ, CurrentSearchRadiusMeters, _consecutiveMismatches, needBigMap);
    }

    /// <summary>
    /// Generates an annular binary mask (1 inside ring, 0 at center player arrow and outer rim)
    /// for minimap terrain correlation matching.
    /// </summary>
    public static byte[] BuildAnnularMask(int width, int height, double innerRatio = 0.22, double outerRatio = 0.88)
    {
        var mask = new byte[width * height];
        var cx = (width - 1) * 0.5;
        var cy = (height - 1) * 0.5;
        var radius = Math.Min(width, height) * 0.5;
        var rInSq = (radius * innerRatio) * (radius * innerRatio);
        var rOutSq = (radius * outerRatio) * (radius * outerRatio);

        for (var y = 0; y < height; y++)
        {
            var dy = y - cy;
            for (var x = 0; x < width; x++)
            {
                var dx = x - cx;
                var dSq = dx * dx + dy * dy;
                mask[y * width + x] = (dSq >= rInSq && dSq <= rOutSq) ? (byte)255 : (byte)0;
            }
        }
        return mask;
    }
}

