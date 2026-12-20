using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia.Farm;

public sealed partial class FarmEngine
{
    private bool _xyz, _airArrival, _departure;
    private FlightHeight? _height;
    private readonly VerticalMotion _vertical = new();
    private long _groundAt, _verticalAt;
    private double? _ground, _plannedZ, _departureZ;
    private int _adjustments;

    private void ConfigureFlight()
    {
        _xyz = true;
        _game.Spatial.Requested |= SpatialFields.Panel;
        if (!_bindings.PreciseFlight && !_bindings.ObserveAltitude) return;
        if (_game.Spatial.Altimeter != null) return;
        _height = new FlightHeight(_game.Speed);
        _game.Spatial.Attach(new Altimetry(Update: (_, fix, restart) =>
        {
            if (restart) _height.Reset();
            if (!fix.Flying) return default;
            var reading = _height.Read(fix.CapturedMs);
            return _bindings.PreciseFlight ? reading : reading with { Mode = "fast" };
        }));
        _game.Spatial.Requested |= SpatialFields.Altitude | SpatialFields.Terrain;
    }

    private void ObserveSpeed(Frame frame, Scene scene, RunContext run, CancellationToken token)
    {
        _height?.Advance(frame.CapturedMs);
        var (food, sample) = _game.Hud.Observe(frame, scene, token, calibrating: true,
            cruising: _mode == Mode.Travel && _keys.Forward && _keys.ForwardHeldMs(run) >= 1200,
            lightEffect: _slotTwo || frame.CapturedMs - _scanSwitchAt < 1200);
        if (food is { } ratio) _game.Speed.Food(ratio);
        if (sample is { } p) _game.Speed.Observe(p.At, p.Speed, DateTimeOffset.UtcNow);
    }

    private bool RecordGround(RunContext run)
    {
        _airArrival = false;
        _groundAt = _lastFixAt;
        _ground = _located && !run.Live.Mounted ? _game.Spatial.Elevation(_here) : null;
        return _ground != null && _bindings.TakeoffRise is >= 0 and <= 100;
    }

    private FarmStep BeginFlight(RunContext run, long now, bool recovery)
    {
        // The optional first Z is a target, never a launch measurement.
        double? floor = _airArrival && _located ? _game.Spatial.Elevation(_here)
            : now - _groundAt is >= 0 and <= 3500 ? _ground : null;
        double? rise = _airArrival ? _bindings.AirTeleportRise : _bindings.TakeoffRise;
        if (floor is not double z || !double.IsFinite(z) || rise is not (>= 0 and <= 100))
            return Failed(run, "nav.heightUnavailable");
        if (!_airArrival) _game.Speed.Launch(_groundAt);
        _height?.Launch(z, rise);
        _plannedZ = z + rise;
        if (_departure)
        {
            var origin = _points[0].Spatial!;
            _departureZ = origin.Vertical == null ? _plannedZ + (_airArrival ? 3 : 0)
                : origin.Vertical.Absolute(_game.Spatial.Elevation(origin.Position));
        }
        _ground = null;
        _airArrival = false;
        _mode = recovery ? Mode.Recover : Mode.Travel;
        if (!recovery) ResetPoint(now);
        return FarmStep.Running;
    }

    private void InterruptHeight(long now, RunContext? run = null)
    {
        if (!_xyz) return;
        if (_vertical.Pending) run?.Send(Drop(_vertical.Ascending ? "jump" : "descend"));
        _ground = null;
        _airArrival = false;
        _vertical.Interrupt(now);
        _height?.Reset(); // Continue only the scheduled remainder, without absolute corrections.
    }

    private void EndFlight(RunContext run, long now)
    {
        InterruptHeight(now, run);
        _vertical.Cancel();
        _verticalAt = 0;
        _plannedZ = null;
    }

    // Hold stationary so even a short or vertical-only leg uses the calibrated stop rates.
    // XY is checked separately on a measured fix, after the vertical lease has expired.
    private FarmStep? AdjustHeight(RunContext run, bool reached)
    {
        long now = run.NowMs;
        if (!_airborne)
        {
            // The normal mount path runs before this check. Combat may briefly block it.
            _keys.Stop(run);
            return now - _pointStartedAt > _points[_index].TimeoutS * 1000
                ? Failed(run, "nav.launchFailed") : FarmStep.Running;
        }
        if (!_flying)
        {
            _keys.Stop(run);
            InterruptHeight(now, run);
            return FarmStep.Running;
        }
        var point = _points[_departure ? 0 : _index].Spatial!;
        double? terrain = point.Vertical?.AboveGround != null ? _game.Spatial.Elevation(point.Position) : null;
        double? goal = _departure ? _departureZ : point.Vertical?.Absolute(terrain);
        double? predicted = _bindings.PreciseFlight ? _height?.Read(now).Z : null;
        if (goal is not double target || (predicted ?? _plannedZ) is not double start)
            return Failed(run, "nav.heightUnavailable");
        double delta = target - start;
        bool inside = _departure ? _here.DistanceTo(point.Position) <= _points[0].ToleranceM : reached;
        if (_departure && !inside) return Failed(run, "nav.originFar");
        if (_vertical.Pending && !_vertical.Ascending && !inside)
        {
            // Drift or a new fix after interruption: re-enter the circle before resuming the remainder.
            run.Send(Drop("descend"));
            _vertical.Interrupt(now);
            _height?.Release(now);
            if (_vertical.Pending) return null;
        }
        if (_verticalAt == 0)
        {
            if (Math.Abs(delta) <= (point.Vertical?.Tolerance ?? .1))
            {
                if (!_departure) return null;
                _departure = false;
                _adjustments = 0;
                return FarmStep.Running;
            }
            if (_adjustments >= 3 || _game.Speed.DurationForDistance(delta, AltitudeMode.Stop, now) is not double seconds)
                return Failed(run, "nav.heightUnavailable");
            // Clear rising terrain before crossing; descend only over the measured destination.
            if (!inside && delta < 0) return null;
            _vertical.Start(seconds);
            _verticalAt = now;
            _adjustments++;
            run.Log.Add("nav.flightHold", $"point={(_departure ? 1 : _index + 1)} precise={predicted.HasValue} target={target:F2} delta={delta:F2} hold={seconds:F3}s");
        }
        else if (_vertical.Pending && predicted.HasValue && (_vertical.Ascending ? delta <= 0 : delta >= 0))
        {
            run.Send(Drop(_vertical.Ascending ? "jump" : "descend"));
            _vertical.Cancel();
        }
        int ms = _vertical.Pulse(now);
        if (ms > 0)
        {
            _keys.Stop(run);
            _stuck.Pause(now / 1000d);
            bool up = _vertical.Ascending;
            run.Send(Hold(up ? "jump" : "descend", ms));
            _height?.Hold(now, ms, up ? VerticalDirection.Up : VerticalDirection.Down, AltitudeMode.Stop);
            run.Status(up ? "nav.ascend" : "nav.descend");
            return FarmStep.Running;
        }
        _height?.Release(now);
        _pointStartedAt += now - _verticalAt;
        _verticalAt = 0;
        _lastTickAt = now;
        _plannedZ = target;
        return FarmStep.Running;
    }
}
