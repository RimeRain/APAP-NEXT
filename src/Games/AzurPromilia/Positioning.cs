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
    private bool _confirmingTeleport;
    private bool _requestedDetail;
    private bool _triedOtherLayer;
    private bool _checkedOrigin;
    private bool _openedRegions;
    private bool _pickedRegion;
    private int _selectorAttempts;
    private long _landingUntil;
    private long _teleportClickedAt;
    private long _detailSeenAt;
    private long _clickUntil;
    private int _registrationMisses;
    private readonly PositionContinuity _continuity = new();
    private int _pans;
    private Pixel? _priorTarget;
    private int _stalledPans;
    private int _zoomAttempts;
    private int _teleportTries;
    private int _teleportClickTries;
    private int _dismissals;
    private int _mapCycles;
    private WorldPoint? _anchor;
    private Waypoint? _boss;
    private WorldPoint? _mapSeed;
    private long _lastAcceptedId = -1;

    public WorldPoint Position => _continuity.Position!.Value;
    public bool AwaitingDetail => _needMap && _anchor.HasValue;
    internal bool ReadingBoss => AwaitingDetail && _boss != null && _requestedDetail;
    public bool InMap => _needMap || _closing;
    public bool InTransit(long now) =>
        (_waitingForLanding && now < _landingUntil) ||
        (_confirmingTeleport && now - _teleportClickedAt < 35000);
    public int Failures => _continuity.Failures;

    public void Reset(WorldPoint? anchor, WorldPoint? hint = null, Waypoint? departure = null, bool requireTeleport = false)
    {
        _needMap = true;
        _closing = _waitingForLanding = _confirmingTeleport = _requestedDetail = _triedOtherLayer = false;
        _checkedOrigin = requireTeleport;
        _openedRegions = _pickedRegion = false;
        _selectorAttempts = _stalledPans = _zoomAttempts = _teleportClickTries = 0;
        _teleportClickedAt = _detailSeenAt = 0;
        _priorTarget = null;
        _anchor = anchor;
        _boss = anchor != null && !string.IsNullOrWhiteSpace(departure?.BossName) ? departure : null;
        _mapSeed = hint;
        _continuity.Reset();
        _registrationMisses = _pans = _dismissals = _teleportTries = _mapCycles = 0;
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
        MiniFix? initial = null;
        // Starting at the selected node is common after a manual teleport or resuming a probe.
        if (!_checkedOrigin && _needMap && _anchor is { } origin && scene is { Page: "ap.world", Overlay: null })
        {
            _checkedOrigin = true;
            var local = game.Locator.LocateMini(frame, scene, null, true, token);
            if (local is { Ambiguous: false, Score: >= .60, Position: { } current } &&
                current.DistanceTo(_boss?.Position ?? origin) < 8 && game.IsCurrent(frame))
            {
                initial = local;
                _continuity.Reset(_boss?.Position ?? origin);
                _anchor = null;
                _needMap = false;
                _mapSeed = current;
                game.Navigation.Reset();
            }
        }
        if (_confirmingTeleport && scene.Overlay != "ap.teleport")
        {
            // Verified that the teleport confirmation overlay closed (loading started or already in world).
            _confirmingTeleport = false;
            _needMap = _requestedDetail = false;
            _mapSeed = _boss?.Position ?? _anchor;
            _anchor = null;
            _continuity.Reset(_mapSeed);
            if (scene.Page == "ap.world")
            {
                _waitingForLanding = false;
                run.Status("nav.landing");
            }
            else
            {
                _waitingForLanding = true;
                _landingUntil = run.NowMs + 35000;
                run.Status("nav.teleporting");
                return LocationState.Observing;
            }
        }
        if (_waitingForLanding)
        {
            if (scene.Page == "ap.world")
            {
                _waitingForLanding = false;
                _continuity.Reset(_mapSeed);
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
                if (!DepartureCheck.Matches(scene, view, frame.Content.Center, _anchor!.Value,
                        _boss?.BossName, _requestedDetail))
                {
                    if (_requestedDetail && run.NowMs < _clickUntil) return LocationState.Observing;
                    // Starting a retry while the previous target is still open must not trap the route.
                    if (_dismissals++ >= 2 || !game.IsCurrent(frame)) return LocationState.Unavailable;
                    _requestedDetail = false;
                    game.Key(run, scene, "menu", 650);
                    run.Status("nav.reselect");
                    return LocationState.Observing;
                }
                if (!_requestedDetail)
                {
                    _requestedDetail = true;
                    _clickUntil = run.NowMs + 2200;
                }
                if (_detailSeenAt == 0)
                {
                    // Let the right-side teleport detail panel finish sliding in before clicking the button.
                    _detailSeenAt = run.NowMs;
                    return LocationState.Observing;
                }
                if (run.NowMs - _detailSeenAt < 350) return LocationState.Observing;
                if (_confirmingTeleport)
                {
                    // Wait briefly for the teleport overlay to close; if it stays open, the click missed—retry immediately.
                    if (run.NowMs - _teleportClickedAt < 1600) return LocationState.Observing;
                    _confirmingTeleport = false;
                    if (_teleportClickTries >= 3)
                    {
                        _requestedDetail = false;
                        run.Status("nav.unavailable");
                        return LocationState.Unavailable;
                    }
                    _clickUntil = run.NowMs + 1750;
                }
                if (!game.IsCurrent(frame)) return LocationState.Observing;
                if (scene.Hits.TryGetValue("teleport", out var teleportBox))
                {
                    var clickAt = teleportBox.Center;
                    game.Act(run, scene, new(InputKind.Click, From: clickAt), 550);
                    _confirmingTeleport = true;
                    _teleportClickedAt = run.NowMs;
                    _teleportClickTries++;
                    run.Log.Add("nav.clickTeleport",
                        $"try={_teleportClickTries} hit={teleportBox.X},{teleportBox.Y},{teleportBox.Width}x{teleportBox.Height} click={clickAt.X},{clickAt.Y} frame={frame.Width}x{frame.Height} content={frame.Content.X},{frame.Content.Y},{frame.Content.Width}x{frame.Content.Height}");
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
        if (frame.Sequence != scene.FrameId || !game.IsCurrent(frame)) return LocationState.Observing;
        // A static observation remains valid, but cannot prove the effect of a command issued from it.
        if (_lastAcceptedId == scene.FrameId)
            return run.LastCommandFrame == scene.FrameId ? LocationState.Observing : LocationState.Measured;
        var seed = _continuity.Position ?? _mapSeed;
        var fix = initial ?? game.Locator.LocateMini(frame, scene, seed, _continuity.Wide || seed == null, token);
        token.ThrowIfCancellationRequested();
        if (!game.IsCurrent(frame)) return LocationState.Observing;
        var check = _continuity.Check(scene, frame.CapturedMs, frame.CaptureId, game.Discontinuity,
            fix, game.Settings.MoveMetersPerSecond, tolerateMissing);
        if (check == PositionCheck.Accept)
        {
            _lastAcceptedId = scene.FrameId;
            _mapCycles = 0;
            run.Measure(Position, fix!.Score);
            return LocationState.Measured;
        }
        if (check == PositionCheck.Wait)
        {
            if (_continuity.Landing) run.Status("nav.landing");
            return LocationState.Observing;
        }
        run.Update(run.Live with { Status = fix?.Ambiguous == true ? "nav.ambiguous" : "nav.searching",
            Pose = null, Confidence = fix?.Score ?? 0, Prediction = null });
        if (check == PositionCheck.Missing) return LocationState.Observing;
        if (++_mapCycles >= 4) return LocationState.Unavailable;
        _mapSeed = _continuity.Position ?? _mapSeed;
        _continuity.RecheckAfterMap();
        _lastAcceptedId = -1;
        _needMap = true;
        _registrationMisses = _pans = 0;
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
                // Allow map pan inertia to settle before re-projecting and clicking the teleport icon.
                game.Act(run, scene, new(InputKind.Drag, DurationMs: 320, From: start, To: end), 900);
                run.Status("nav.panning");
                return LocationState.Observing;
            }
            if (++_teleportTries > 3) return LocationState.Unavailable;
            _detailSeenAt = 0;
            game.Act(run, scene, new(InputKind.Click, From: target), 650);
            _requestedDetail = true;
            _clickUntil = run.NowMs + 2200;
            run.Status("nav.selectAnchor");
            return LocationState.Observing;
        }
        if (fix.Position is { } player)
        {
            _mapSeed = player;
            if (!_continuity.Landing) run.Measure(player, fix.Score);
        }
        _needMap = false;
        _closing = true;
        game.Navigation.Reset();
        return LocationState.Observing;
    }
}
