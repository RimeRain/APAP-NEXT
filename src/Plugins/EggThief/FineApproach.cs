using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.EggThief;

// Re-estimate the response after each isolated pulse. The camera, not the character arrow,
// defines the movement axes. Do not carry the acceleration estimate across a dismount.
public sealed class FineApproach(AtlasInfo atlas, bool airborne)
{
    private readonly Queue<(WorldPoint At, long Time)> _window = [];
    private WorldPoint? _last;
    private WorldPoint? _probeStart;
    private static readonly string[][] Directions = [
        ["forward"], ["forward", "right"], ["right"], ["backward", "right"],
        ["backward"], ["backward", "left"], ["left"], ["forward", "left"]
    ];
    private double _rate = airborne ? 7.5 : 4;
    private int _lastMs;
    private double _axis;
    private double? _observedCamera;

    public WorldPoint? Stable(WorldPoint p, long time, double spread)
    {
        if (_window.TryPeek(out var first) && time - first.Time > 1250) _window.Clear();
        _window.Enqueue((p, time));
        if (_window.Count > 3) _window.Dequeue();
        if (_window.Count != 3 || time - _window.Peek().Time < 85) return null;
        double Median(IEnumerable<double> values) => values.Order().ElementAt(1);
        var center = new WorldPoint(Median(_window.Select(i => i.At.X)), Median(_window.Select(i => i.At.Y)));
        if (_window.Any(i => atlas.DistanceMeters(i.At, center) > spread)) return null;
        if (_last is { } start)
        {
            double meters = atlas.DistanceMeters(start, center);
            if (meters is > .24 and < 4)
            {
                _rate = .6 * _rate + .4 * Math.Clamp(1000 * meters / _lastMs, 2, airborne ? 18 : 9);
                _observedCamera = Geometry.Bearing(start, center) - _axis;
            }
            // Several very short W pulses can each be below the noise floor.
            if (_probeStart is { } probe && atlas.DistanceMeters(probe, center) is > .3 and < 3)
            {
                _observedCamera = Geometry.Bearing(probe, center);
                _probeStart = null;
            }
            _last = null;
        }
        return center;
    }

    public void Clear() => _window.Clear();

    public (string[] Keys, int Ms) Step(WorldPoint position, WorldPoint target, double? camera, int attempt, bool narrow)
    {
        double distance = atlas.DistanceMeters(position, target);
        double? facing = _observedCamera ?? camera;
        bool probe = facing == null;
        double turn = Geometry.Turn(facing ?? 0, Geometry.Bearing(position, target));
        int eighth = probe ? 0 : (int)Math.Round(turn / 45);
        bool search = !airborne && distance <= (narrow ? .38 : .75);
        if (search) eighth = (attempt % 4) * 2;
        if (probe && !search) _probeStart ??= position;
        else _probeStart = null;
        _axis = eighth * 45;
        _last = position;
        _window.Clear();
        _lastMs = probe || search ? (narrow ? 45 : 65) :
            (int)Math.Clamp(720 * distance / _rate, narrow ? 32 : 45, airborne ? 260 : narrow ? 90 : 185);
        return (Directions[(eighth + 8) % 8], _lastMs);
    }
}
