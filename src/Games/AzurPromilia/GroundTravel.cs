using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public enum Arrival { Approaching, Confirmed, Skip }

/// <summary>One destination at a time. A transport request never advances the waypoint itself.</summary>
public sealed class GroundTravel
{
    private readonly GameSession _game;
    private readonly Positioning _position;
    private readonly Movement _movement;
    private readonly WorldPoint[] _anchors;
    private readonly HashSet<WorldPoint> _used = [];
    private Waypoint? _target;
    private int _continuity;
    private long _noPromptAt;
    private long _lastInteract;
    private int _interactions;
    private int _reanchors;
    private double _best;
    private bool _wasControlling;
    private bool _atDestination;
    private bool _canContinue;

    public GroundTravel(GameSession game, AtlasInfo atlas, Route route)
    {
        _game = game;
        _position = new Positioning(game);
        _movement = new Movement(game.Settings, new GroundPlanner(atlas, route));
        _anchors = route.Points.Where(p => p.Teleport.HasValue).Select(p => p.Teleport!.Value).Distinct().ToArray();
    }

    public void Target(Waypoint point, WorldPoint? lastMeasured, bool continuous, bool canContinue)
    {
        _target = point;
        _used.Clear();
        _reanchors = 0;
        _best = double.PositiveInfinity;
        bool carry = continuous && _canContinue && _wasControlling;
        _canContinue = canContinue;
        _movement.Reset(newTarget: true, keepMotion: carry);
        _interactions = 0;
        _lastInteract = _noPromptAt = 0;
        _atDestination = false;
        _wasControlling = carry;
        if (!continuous || point.Teleport != null) _position.Reset(point.Teleport, lastMeasured);
        if (point.Teleport is { } a) _used.Add(a);
        _continuity = _game.Discontinuity;
    }

    public void Reobserve()
    {
        _movement.Reset();
        _position.Reset(null);
        _lastInteract = _noPromptAt = 0;
        _wasControlling = _atDestination = false;
        _continuity = _game.Discontinuity;
    }

    public async ValueTask<Arrival> AdvanceAsync(Frame? frame, RunContext run, CancellationToken token)
    {
        var target = _target!;
        var scene = await _game.ObserveAsync(frame, run, token, acceptTeleport: _position.AwaitingDetail,
            lookForInteraction: _atDestination && target.Kind == WaypointKind.Interact, seekMap: _position.InMap)
            .ConfigureAwait(false);
        if (_game.Discontinuity != _continuity)
        {
            // Never replay movement samples or a half-completed interaction after combat or capture loss.
            if (_wasControlling) Reobserve();
            _continuity = _game.Discontinuity;
        }
        if (scene == null || frame == null) return Arrival.Approaching;

        if (_lastInteract != 0 && _atDestination && scene.Page == "ap.world" &&
            !scene.Hits.ContainsKey("interact") && run.NowMs - _lastInteract < 4500)
        {
            run.Status("nav.interacted");
            return Arrival.Confirmed;
        }
        if (scene.Page != "ap.world" && _wasControlling)
        {
            _movement.Halt(run, false);
            Reobserve();
        }
        var state = _position.Observe(frame, scene, run, token);
        if (!_game.IsCurrent(frame)) return Arrival.Approaching;
        if (state == LocationState.Unavailable) return Recovery(run, "nav.locationFailed");
        if (state == LocationState.Observing)
        {
            if (_position.Failures >= 2 || _position.InMap)
                _movement.Halt(run, scene.Page == "ap.world");
            return Arrival.Approaching;
        }
        _wasControlling = true;
        var here = _position.Position;
        double remaining = here.DistanceTo(target.Position);
        if (remaining + 2 < _best)
        {
            if (double.IsFinite(_best)) _reanchors = 0;
            _best = remaining;
        }
        var result = _movement.Advance(frame, scene, target, here, _canContinue, run, token);
        switch (result)
        {
            case DriveResult.Arrived:
                _atDestination = true;
                if (target.Kind != WaypointKind.Interact) return Arrival.Confirmed;
                return Interact(scene, run);
            case DriveResult.NoPath:
                _movement.Halt(run, true);
                return Recovery(run, "nav.gap");
            case DriveResult.Blocked:
            case DriveResult.Reanchor:
                return Recovery(run, "nav.reanchor");
            default:
                _atDestination = false;
                return Arrival.Approaching;
        }
    }

    private Arrival Interact(Scene scene, RunContext run)
    {
        if (_lastInteract > 0 && run.NowMs - _lastInteract < 1600) return Arrival.Approaching;
        if (scene.Hits.ContainsKey("interact") && _interactions < 3)
        {
            _game.Key(run, scene, "interact", 350);
            _lastInteract = run.NowMs;
            _interactions++;
            run.Status("nav.interacting");
            return Arrival.Approaching;
        }
        _noPromptAt = _noPromptAt == 0 ? run.NowMs : _noPromptAt;
        if (run.NowMs - _noPromptAt < 3000) return Arrival.Approaching;
        run.Log.Add("nav.noInteraction");
        return Arrival.Skip;
    }

    private Arrival Recovery(RunContext run, string reason)
    {
        _movement.Halt(run, false);
        run.Log.Add(reason);
        if (_reanchors >= 2) return Arrival.Skip;
        _reanchors++;
        var nearest = _anchors.Where(p => !_used.Contains(p))
            .OrderBy(p => p.DistanceTo(_target!.Position)).Select(p => (WorldPoint?)p).FirstOrDefault();
        if (nearest is { } anchor) _used.Add(anchor);
        _position.Reset(nearest);
        _movement.Reset();
        _wasControlling = false;
        return Arrival.Approaching;
    }
}
