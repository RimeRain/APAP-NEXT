using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public enum LocationState { Observing, Measured, Unavailable }

/// <summary>Teleport markers on a map are destinations to click, never observations of the player's landing.</summary>
public sealed class Positioning(GameSession game)
{
    private bool _needMap = true;
    private bool _closing;
    private bool _waitingForLanding;
    private bool _requestedDetail;
    private bool _triedOtherLayer;
    private bool _checkedOrigin;
    private bool _openedRegions;
    private bool _pickedRegion;
    private int _selectorAttempts;
    private long _landingUntil;
    private long _clickUntil;
    private int _registrationMisses;
    private int _miniMisses;
    private int _pans;
    private Pixel? _priorTarget;
    private int _stalledPans;
    private int _zoomAttempts;
    private int _teleportTries;
    private int _mapCycles;
    private WorldPoint? _anchor;
    private WorldPoint? _mapSeed;
    private WorldPoint? _latest;
    private long _lastSample;
    private int _jumps;
    private long _lastAcceptedId = -1;

    public WorldPoint Position => _latest!.Value;
    public bool AwaitingDetail => _needMap && _anchor.HasValue;
    public bool InMap => _needMap || _closing;
    public bool InTransit(long now) => _waitingForLanding && now < _landingUntil;
    public int Failures => _miniMisses;

    public void Reset(WorldPoint? anchor, WorldPoint? hint = null)
    {
        _needMap = true;
        _closing = _waitingForLanding = _requestedDetail = _triedOtherLayer = false;
        _checkedOrigin = _openedRegions = _pickedRegion = false;
        _selectorAttempts = _stalledPans = _zoomAttempts = 0;
        _priorTarget = null;
        _anchor = anchor;
        _mapSeed = hint;
        _latest = null;
        _registrationMisses = _miniMisses = _pans = _teleportTries = _mapCycles = _jumps = 0;
        _lastAcceptedId = -1;
        game.Navigation.Reset();
    }

    public LocationState Observe(Frame frame, Scene scene, RunContext run, CancellationToken token, bool tolerateMissing = false)
    {
        if (game.Locator == null)
        {
            run.Status("atlas.required");
            return LocationState.Unavailable;
        }
        // Starting at the selected node is common after a manual teleport or resuming a probe.
        if (!_checkedOrigin && _needMap && _anchor is { } origin && scene is { Page: "ap.world", Overlay: null })
        {
            _checkedOrigin = true;
            var local = game.Locator.LocateMini(frame, scene, null, true, token);
            if (local is { Ambiguous: false, Score: >= .60, Position: { } current } &&
                current.DistanceTo(origin) < 8 && game.IsCurrent(frame))
            {
                _anchor = null;
                _needMap = false;
                _mapSeed = current;
                game.Navigation.Reset();
            }
        }
        if (_waitingForLanding)
        {
            if (scene.Page == "ap.world")
            {
                _waitingForLanding = false;
                _miniMisses = _jumps = 0;
                run.Status("nav.landing");
            }
            else if (run.NowMs < _landingUntil)
            {
                run.Status("nav.teleporting");
                return LocationState.Observing;
            }
            else
            {
                _waitingForLanding = false;
                _needMap = true;
            }
        }
        if (_needMap)
        {
            if (scene.Page is "ap.map" or "ap.region" && scene.Overlay == null && _anchor != null)
            {
                var wanted = "mapName." + game.TargetMap;
                var other = game.TargetMap == "felis" ? "mapName.sprout-valley" : "mapName.felis";
                bool selector = scene.Hits.ContainsKey("worldTitle") && !scene.Hits.ContainsKey("mapSwitch")
                    && !scene.Hits.ContainsKey("adventureMap")
                    && scene.Hits.ContainsKey(wanted) && scene.Hits.ContainsKey(other);
                if (selector && _selectorAttempts < 2 && scene.Hits.TryGetValue(wanted, out var region))
                {
                    // First try the label itself. Its illustration is directly above it on the world map.
                    var at = region.Center;
                    if (_selectorAttempts++ > 0) at = at with { Y = at.Y - (int)(frame.Height * .09) };
                    if (!frame.Content.Contains(at)) return LocationState.Unavailable;
                    game.Act(run, scene, new(InputKind.Click, From: at), 1800);
                    _pickedRegion = true;
                    _registrationMisses = 0;
                    run.Status("nav.pickRegion");
                    return LocationState.Observing;
                }
                if (_pans == 0 && !_openedRegions && !_pickedRegion && scene.Hits.ContainsKey(other) &&
                    !scene.Hits.ContainsKey(wanted) && game.Click(run, scene, "mapSwitch", 1250))
                {
                    _openedRegions = true;
                    _registrationMisses = 0;
                    run.Status("nav.openRegions");
                    return LocationState.Observing;
                }
            }
            if (scene.Overlay == "ap.teleport" && AwaitingDetail)
            {
                // A neighbouring marker may catch the click. Re-check the centred anchor after the panel animates.
                var view = game.CurrentMap ?? game.Locator.LocateMap(frame, scene, token);
                if (scene.Hits.ContainsKey("danger") || scene.Hits.ContainsKey("transportCost"))
                    return LocationState.Unavailable;
                if (view == null || !scene.Hits.ContainsKey("teleportTitle") ||
                    view.Unproject(frame.Content.Center).DistanceTo(_anchor!.Value) > 3)
                    return _requestedDetail && run.NowMs < _clickUntil
                        ? LocationState.Observing : LocationState.Unavailable;
                if (!_requestedDetail)
                {
                    _requestedDetail = true;
                    _clickUntil = run.NowMs + 1750;
                }
                if (!game.IsCurrent(frame)) return LocationState.Observing;
                if (game.Click(run, scene, "teleport", 500))
                {
                    _needMap = _requestedDetail = false;
                    _mapSeed = _anchor;
                    _anchor = null;
                    _latest = null;
                    _waitingForLanding = true;
                    _landingUntil = run.NowMs + 35000;
                    run.Status("nav.teleporting");
                    return LocationState.Observing;
                }
                if (run.NowMs < _clickUntil) return LocationState.Observing;
                _requestedDetail = false;
                run.Status("nav.unavailable");
                return LocationState.Unavailable;
            }
            if (scene.Page is not ("ap.map" or "ap.region"))
            {
                var move = game.Navigation.Go(game, scene, "ap.map", run);
                if (move != NavigationState.Unavailable) return LocationState.Observing;
                // A hidden shortcut need not disable a visible mini-map.
                if (scene.Page == "ap.world" && _anchor == null && scene.MiniMap != null)
                    _needMap = false;
                else return LocationState.Unavailable;
            }
            else return Register(frame, scene, run, token);
        }
        if (scene.Page != "ap.world")
        {
            var move = game.Navigation.Go(game, scene, "ap.world", run);
            return move == NavigationState.Unavailable ? LocationState.Unavailable : LocationState.Observing;
        }
        _closing = false;
        // A static observation remains valid, but cannot prove the effect of a command issued from it.
        if (_lastAcceptedId == scene.FrameId)
            return run.LastCommandFrame == scene.FrameId ? LocationState.Observing : LocationState.Measured;
        var seed = _latest ?? _mapSeed;
        bool wide = _miniMisses >= 2 || seed == null;
        var fix = game.Locator.LocateMini(frame, scene, seed, wide, token);
        token.ThrowIfCancellationRequested();
        if (fix?.Position is { } measured && !fix.Ambiguous)
        {
            double dt = Math.Max(0, (frame.CapturedMs - _lastSample) / 1000.0);
            bool jump = _latest is { } prev &&
                prev.DistanceTo(measured) > 8 + Math.Min(3, dt) * game.Settings.MoveMetersPerSecond * 2.2;
            if (!jump)
            {
                _latest = measured;
                _lastSample = frame.CapturedMs;
                _lastAcceptedId = scene.FrameId;
                _miniMisses = _mapCycles = _jumps = 0;
                run.Measure(measured, fix.Score);
                return LocationState.Measured;
            }
            if (!tolerateMissing) _jumps++;
        }
        if (tolerateMissing) return LocationState.Observing;
        _miniMisses++;
        run.Update(run.Live with { Status = fix?.Ambiguous == true ? "nav.ambiguous" : "nav.searching",
            Pose = null, Confidence = fix?.Score ?? 0, Prediction = null });
        if (_miniMisses < 5 && _jumps < 2) return LocationState.Observing;
        if (++_mapCycles >= 4) return LocationState.Unavailable;
        _mapSeed = _latest ?? _mapSeed;
        _latest = null;
        _needMap = true;
        _registrationMisses = _miniMisses = _jumps = _pans = 0;
        _triedOtherLayer = false;
        run.Status("nav.relocate");
        game.Navigation.Reset();
        return LocationState.Observing;
    }

    private LocationState Register(Frame frame, Scene scene, RunContext run, CancellationToken token)
    {
        if (_requestedDetail && run.NowMs < _clickUntil) return LocationState.Observing;
        _requestedDetail = false;
        run.Status("nav.registering");
        var fix = game.CurrentMap ?? game.Locator!.LocateMap(frame, scene, token);
        token.ThrowIfCancellationRequested();
        if (fix == null)
        {
            if (++_registrationMisses < 2) return LocationState.Observing;
            if (_anchor != null && _pans == 0 && !_openedRegions && !_pickedRegion &&
                !scene.Hits.ContainsKey("mapName." + game.TargetMap) && game.Click(run, scene, "mapSwitch", 1250))
            {
                _openedRegions = true;
                _registrationMisses = 0;
                run.Status("nav.openRegions");
                return LocationState.Observing;
            }
            if (!_triedOtherLayer && scene.Page == "ap.map" && scene.Hits.ContainsKey("region"))
            {
                _triedOtherLayer = true;
                _registrationMisses = 0;
                game.Navigation.Go(game, scene, "ap.region", run);
                return LocationState.Observing;
            }
            if (_anchor != null) return LocationState.Unavailable;
            // Return to the measured local terrain when the map has no distinctive features.
            _needMap = false;
            _closing = true;
            game.Navigation.Reset();
            return LocationState.Observing;
        }

        if (_anchor is { } anchor)
        {
            var target = fix.Project(anchor);
            var box = fix.Viewport.Intersect(frame.Content);
            if (box.Width < 40 || box.Height < 40) return LocationState.Unavailable;
            var safe = new PixelRect(box.X + 14, box.Y + 14, box.Width - 28, box.Height - 28);
            if (!safe.Contains(target))
            {
                if (++_pans > 12) return LocationState.Unavailable;
                bool stalled = _priorTarget is { } prior && Math.Abs(prior.X - target.X) < 28 &&
                    Math.Abs(prior.Y - target.Y) < 28;
                _stalledPans = stalled ? _stalledPans + 1 : 0;
                _priorTarget = target;
                if (_stalledPans >= 3)
                {
                    if (++_zoomAttempts > 2) return LocationState.Unavailable;
                    game.Act(run, scene, new(InputKind.Scroll, From: safe.Center, Value: -240), 900);
                    _priorTarget = null;
                    _stalledPans = 0;
                    run.Status("nav.panning");
                    return LocationState.Observing;
                }
                var (start, end) = Geometry.MapPan(safe, target, _stalledPans);
                game.Act(run, scene, new(InputKind.Drag, DurationMs: 320, From: start, To: end), 660);
                run.Status("nav.panning");
                return LocationState.Observing;
            }
            if (++_teleportTries > 3) return LocationState.Unavailable;
            game.Act(run, scene, new(InputKind.Click, From: target), 330);
            _requestedDetail = true;
            _clickUntil = run.NowMs + 1750;
            run.Status("nav.selectAnchor");
            return LocationState.Observing;
        }
        if (fix.Position is { } player)
        {
            _mapSeed = player;
            run.Measure(player, fix.Score);
        }
        _needMap = false;
        _closing = true;
        game.Navigation.Reset();
        return LocationState.Observing;
    }
}
