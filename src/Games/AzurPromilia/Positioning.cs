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
    private long _landingUntil;
    private long _clickUntil;
    private int _registrationMisses;
    private int _miniMisses;
    private int _pans;
    private int _teleportTries;
    private int _mapCycles;
    private WorldPoint? _anchor;
    private WorldPoint? _mapSeed;
    private WorldPoint? _latest;
    private long _lastSample;
    private int _jumps;
    private long _lastAcceptedId = -1;

    public WorldPoint Position => _latest!.Value;
    public bool AwaitingDetail => _anchor.HasValue && _requestedDetail;
    public bool InMap => _needMap || _closing || _waitingForLanding;
    public int Failures => _miniMisses;

    public void Reset(WorldPoint? anchor, WorldPoint? hint = null)
    {
        _needMap = true;
        _closing = _waitingForLanding = _requestedDetail = _triedOtherLayer = false;
        _anchor = anchor;
        _mapSeed = hint;
        _latest = null;
        _registrationMisses = _miniMisses = _pans = _teleportTries = _mapCycles = _jumps = 0;
        _lastAcceptedId = -1;
        game.Navigation.Reset();
    }

    public LocationState Observe(Frame frame, Scene scene, RunContext run, CancellationToken token)
    {
        if (game.Locator == null)
        {
            run.Status("atlas.required");
            return LocationState.Unavailable;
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
            if (scene.Overlay == "ap.teleport" && AwaitingDetail)
            {
                if (game.Click(run, scene, "teleport", 500))
                {
                    _needMap = _requestedDetail = false;
                    _mapSeed = _anchor;
                    _anchor = null;
                    _latest = null;
                    _waitingForLanding = true;
                    _landingUntil = run.NowMs + 18000;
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
            _jumps++;
        }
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
                var start = safe.Center;
                var end = new Pixel(
                    start.X + Math.Clamp(start.X - target.X, -safe.Width / 3, safe.Width / 3),
                    start.Y + Math.Clamp(start.Y - target.Y, -safe.Height / 3, safe.Height / 3));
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
