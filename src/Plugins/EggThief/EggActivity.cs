using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;
using Apap.Games.AzurPromilia.Base;

namespace Apap.Plugins.EggThief;

public sealed record EggResult(DateTimeOffset Time, string Map, string Id, string Name, string Reason,
    WorldPoint? Measured, double? Error, int Attempts, string? Evidence = null);

public sealed class EggActivity : IActivity
{
    public static readonly PluginSpec Spec = new("egg", "task.egg", "1.0.0",
        ["category", "targets", "rescan"], OutputField.Actions, OutputField.Skipped);

    public static bool Accepts(Job job) => GameLibrary.Supported(job.Category) && job.Rounds == 1 &&
        job is { RouteId: "", Resume: false, Loop: false, IntervalSec: 0 } && (job.Targets == null || job.Targets is { Length: > 0 and <= 128 } &&
        job.Targets.All(t => !string.IsNullOrWhiteSpace(t) && t.Length <= 100) &&
        job.Targets.Distinct().Count() == job.Targets.Length);

    private enum Stage { Depart, Travel, Center, Hover, Land, Ground, Reward }
    private readonly GameSession _game;
    private readonly AtlasInfo _atlas;
    private readonly EggStop[] _plan;
    private readonly EggReader _reader;
    private readonly ConfirmTracker _walking = new(2, 2);
    private readonly Action<EggResult, byte[]?> _record;
    private readonly DateTime _day;
    private readonly string _label;
    private int _index, _waypoint, _completed, _retries, _steps, _landings, _interactions;
    private bool _connect, _assigned, _jumped, _alternate, _closing;
    private long _until, _deadline, _lastFrame = -1, _nextRead;
    private int _discontinuity;
    private Stage _stage;
    private IRouteTravel? _travel;
    private EggLeg _leg = null!;
    private FineApproach _fine = null!;
    private WorldPoint? _hint, _measured;
    private EggReceipt? _before;
    private sealed record Skip(long Run, string Id);
    private Skip? _skip;

    public IReadOnlyList<EggStop> Stops => _plan;
    public int Count => _plan.Length;
    public bool ResumeAfterTakeover => true;
    public string Label => _label;
    public string MapId => _atlas.Id;
    private Nest Current => _plan[_index].Nest;
    private WorldPoint Aim => _stage == Stage.Center ? _leg.Route.Points[_waypoint - 1].Position : Current.At;

    public EggActivity(GameSession game, AtlasInfo atlas, EggStop[] plan, DateTime day, string label,
        string content, Action<EggResult, byte[]?> record)
    {
        (_game, _atlas, _plan, _day, _label, _record) = (game, atlas, plan, day, label, record);
        _reader = new(content, game);
    }

    public void SkipCurrent(long run, string id) => Interlocked.Exchange(ref _skip, new(run, id));

    public void Reset(long releasedAt)
    {
        _game.Reset();
        _game.Spatial.Attach(null);
        _connect = false;
        _stage = Stage.Depart;
        _before = null;
        _walking.Reset();
        _lastFrame = -1;
        _until = releasedAt + 240;
    }

    private void Begin(RunContext run)
    {
        var stop = _plan[_index];
        _leg = _connect ? stop.Preferred : _alternate ? stop.Alternate ?? stop.Direct : stop.Direct;
        _game.Spatial.Attach(null);
        _travel = RouteMovement.Depart(_game, _atlas, _leg.Route, _leg.OriginZ);
        _waypoint = _landings = _steps = 0;
        _assigned = _jumped = false;
        _hint = _leg.Route.Points[0].Teleport == null ? _measured : null;
        _measured = null;
        _deadline = run.NowMs + (long)(_leg.Seconds * 2400) + 55000;
        _stage = Stage.Travel;
        run.Log.Add("egg.depart", $"{Current.Id} attempt={_retries + 1} via={_leg.Route.Points.Length - 3} " +
            $"from={_hint} narrow={_leg.Narrow} z={_leg.OriginZ:F2}->{Current.Z:F2}");
        run.Update(run.Live with { ActiveLine = Current.Id, GoalIndex = _index, Status = "egg.depart",
            Pose = _hint, Target = Current.At, Prediction = null, Rejoin = null });
    }

    private StepResult Finish(RunContext run)
    {
        run.Submit(Spec, OutputField.Actions, _completed);
        run.Submit(Spec, OutputField.Skipped, Count - _completed);
        if (_completed == Count)
        {
            if (Count == 0) run.Describe("egg.empty");
            return StepResult.Done;
        }
        run.Warn("egg.incomplete");
        if (run.FailureReason.Length == 0) run.Fail("egg.incomplete");
        return _completed == 0 ? StepResult.Unavailable : StepResult.Partial;
    }

    private StepResult Next(RunContext run, string reason, byte[]? jpeg = null)
    {
        run.Release();
        bool success = reason == "egg.taken";
        if (success) _completed++;
        double? error = _measured is { } point ? _atlas.DistanceMeters(point, Current.At) : null;
        _record(new(DateTimeOffset.UtcNow, MapId, Current.Id, Current.Name, reason, _measured, error, _retries + 1), jpeg);
        run.Log.Add(reason, $"{Current.Id} d={error:F2}m tries={_retries + 1}");
        _index++;
        _retries = _interactions = 0;
        _alternate = false;
        Reset(run.NowMs);
        _connect = success && error <= 1.5;
        _until = run.NowMs + (success ? 900 : 350);
        run.Update(run.Live with { Status = reason, CompletedActions = _completed, GoalIndex = _index,
            Target = null, ActiveLine = null, Prediction = null });
        return !_closing && _index >= Count ? Finish(run) : StepResult.Continue;
    }

    private StepResult Retry(RunContext run, string reason)
    {
        if (_retries >= 1 || _interactions >= 3) return Next(run, reason);
        run.Release();
        run.Log.Add("egg.retry", $"{Current.Id} {reason}");
        _alternate = _leg.Route.Points[0].Teleport.HasValue && _stage == Stage.Travel;
        _retries++;
        Reset(run.NowMs);
        return StepResult.Continue;
    }

    public async ValueTask<StepResult> AdvanceAsync(Frame? frame, RunContext run, CancellationToken cancel)
    {
        if (_closing)
        {
            // Let normal page recovery dismiss a confirmed card, including on the final nest.
            if (run.NowMs < _until) return StepResult.Continue;
            var world = await _game.ObserveAsync(frame, run, cancel).ConfigureAwait(false);
            if (world is not { Page: "ap.world", Overlay: null } && run.NowMs < _until + 5500 &&
                _game.BlockedReason == null) return StepResult.Continue;
            _closing = false;
            if (_game.BlockedReason is { } obstruction && _index < Count) return run.Unavailable(obstruction);
        }
        if (_index >= Count) return Finish(run);
        if (DiscoverySnapshot.ScanDay(DateTimeOffset.UtcNow) != _day)
        {
            run.Release();
            run.Warn("egg.newDay");
            return Finish(run);
        }
        if (Interlocked.Exchange(ref _skip, null) is { } skip && skip.Run == run.Id && skip.Id == Current.Id)
            return Next(run, "egg.skipped");
        if (run.NowMs < _until) return StepResult.Continue;
        if (_stage == Stage.Depart) Begin(run);
        if (_stage == Stage.Travel) return await Travel(frame, run, cancel).ConfigureAwait(false);
        if (_stage == Stage.Reward && run.NowMs > _deadline)
        {
            if (_interactions >= 3) return Next(run, "egg.unverified");
            Settle(Stage.Ground, run, 12000);
        }
        if (run.NowMs > _deadline) return Retry(run, _stage == Stage.Ground ? "egg.noPrompt" : "egg.unstable");
        if (frame == null || frame.Sequence == _lastFrame || frame.CapturedMs < _until ||
            frame.CapturedMs < _nextRead || !Usable(frame, run)) return StepResult.Continue;
        _lastFrame = frame.Sequence;
        if (_stage == Stage.Reward) return await CheckReward(frame, run, cancel).ConfigureAwait(false);
        var scene = await _game.ObserveAsync(frame, run, cancel).ConfigureAwait(false);
        if (_game.BlockedReason is { } blocked) return run.Unavailable(blocked);
        if (_game.Discontinuity != _discontinuity) return Retry(run, "egg.interrupted");
        if (scene is not { Page: "ap.world", Overlay: null, InCombat: false } || !Usable(frame, run))
        {
            _fine.Clear();
            return StepResult.Continue;
        }
        return await Position(frame, scene, run, cancel).ConfigureAwait(false);
    }

    private bool Usable(Frame frame, RunContext run) => _game.IsCurrent(frame) &&
        (_game.Foreground || _game.Settings.Device.Input?.Keyboard == InputChannel.PostMessage) &&
        run.NowMs - frame.CapturedMs is >= 0 and < 1300;

    private async ValueTask<StepResult> Travel(Frame? frame, RunContext run, CancellationToken token)
    {
        if (run.NowMs > _deadline) return Retry(run, "egg.flightTimeout");
        var points = _leg.Route.Points;
        if (!_assigned)
        {
            _travel!.Target(_waypoint, _hint, _waypoint > 0, _waypoint == points.Length - 1);
            _assigned = true;
            run.Update(run.Live with { Target = points[_waypoint].Position, Status = "egg.fly" });
        }
        var arrival = await _travel!.AdvanceAsync(frame, run, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (arrival == Arrival.Approaching) return StepResult.Continue;
        if (arrival == Arrival.Review) return StepResult.Review;
        if (_game.BlockedReason is { } blocked) return run.Unavailable(blocked);
        if (arrival != Arrival.Confirmed) return Retry(run, run.FailureReason.Length > 0 ? run.FailureReason : "egg.flightFailed");
        _hint = run.Live.Pose;
        _assigned = false;
        _waypoint++;
        if (_waypoint > 1 && _waypoint < points.Length && points[_waypoint - 1].Position == points[_waypoint].Position)
            Settle(Stage.Center, run, 16000);
        if (_waypoint == points.Length) Settle(Stage.Hover, run, 18000);
        return StepResult.Continue;
    }

    private void Settle(Stage stage, RunContext run, int timeout)
    {
        run.Release();
        _fine = new(_atlas, stage != Stage.Ground);
        _discontinuity = _game.Discontinuity;
        _stage = stage;
        _steps = 0;
        _until = run.NowMs + 320;
        _deadline = run.NowMs + timeout;
        run.Status(stage == Stage.Ground ? "egg.search" : "egg.align");
    }

    private async ValueTask<StepResult> Position(Frame frame, Scene scene, RunContext run, CancellationToken token)
    {
        if (_stage == Stage.Land && scene.Mounted)
        {
            _walking.Reset();
            if (_landings >= 2) return Retry(run, "egg.mount");
            Dismount(scene, run);
            return StepResult.Continue;
        }
        if (_stage == Stage.Land && !scene.Mounted)
        {
            if (_walking.ConfirmCurrent(true, frame.CapturedMs, 95)) Settle(Stage.Ground, run, 20500);
            return StepResult.Continue;
        }
        bool ground = _stage == Stage.Ground;
        // A slightly low estimate can leave the mount standing on a ledge.
        bool perched = _stage == Stage.Hover && scene.Mounted && !scene.Flying && run.NowMs - _until >= 1000;
        if (ground ? scene.Mounted : !scene.Flying && !perched)
        {
            _fine.Clear();
            return StepResult.Continue;
        }
        _nextRead = frame.CapturedMs + 80;
        if (_game.Locator!.LocatePrecise(frame, scene, _hint ?? Aim, token) is not { Position: { } p } fix ||
            _atlas.DistanceMeters(p, Aim) > 9 || _leg.Narrow && fix.Score < .45)
        {
            _fine.Clear();
            return StepResult.Continue;
        }
        run.Measure(p, fix.Score, run.Live with { CameraDeg = scene.CameraDeg, HeadingDeg = scene.HeadingDeg });
        _hint = p;
        var stable = _fine.Stable(p, frame.CapturedMs, _leg.Narrow ? .22 : .35);
        if (stable is not { } here) return StepResult.Continue;
        _measured = here;
        double distance = _atlas.DistanceMeters(here, Aim);
        if (ground && _interactions >= 3) return Next(run, "egg.unverified");
        if (ground && distance <= 6 && await _reader.Prompt(frame, token).ConfigureAwait(false))
        {
            _before = await _reader.Reward(frame, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!Usable(frame, run)) return StepResult.Continue;
            _interactions++;
            _game.Act(run, scene, new(InputKind.Tap, _game.Settings.Bindings["interact"], 800), 850);
            _stage = Stage.Reward;
            _until = run.NowMs + 750;
            _deadline = run.NowMs + 4300;
            run.Status("egg.check");
            return StepResult.Continue;
        }
        if (!Usable(frame, run)) return StepResult.Continue;
        if (_stage == Stage.Center && distance <= (_leg.Narrow || _leg.SideEntry ? .65 : 1.1))
        {
            _stage = Stage.Travel;
            _deadline = run.NowMs + 85000;
            return StepResult.Continue;
        }
        if (_stage == Stage.Hover && (distance <= (_leg.Narrow ? .32 : .62) ||
            !_leg.Narrow && _steps >= 9 && distance <= 1.4))
        {
            Dismount(scene, run);
            return StepResult.Continue;
        }
        if (perched) return Retry(run, "egg.unstable");
        if (_steps >= (ground ? 10 : 14) || ground && distance > (_leg.Narrow ? 2 : 4.5))
            return Retry(run, ground ? "egg.noPrompt" : "egg.unstable");
        if (ground && !_leg.Narrow && _steps >= 6 && !_jumped && distance > .8)
        {
            _jumped = true;
            _game.Key(run, scene, "jump", 720);
            _until = run.NowMs + 820;
            _fine.Clear();
            return StepResult.Continue;
        }
        double? camera = _game.Locator.ReadCamera(frame, scene, p, fix.Score)?.Angle ?? scene.CameraDeg;
        var step = _fine.Step(here, Aim, camera, _steps++, _leg.Narrow);
        foreach (var key in step.Keys)
            run.Send(new(InputKind.Tap, _game.Settings.Bindings[key], step.Ms));
        _until = run.NowMs + step.Ms + (ground ? 295 : 410);
        run.Log.Add("egg.adjust", $"{Current.Id} {_stage} d={distance:F2} score={fix.Score:F2} " +
            $"camera={camera:F0} {string.Join('+', step.Keys)} {step.Ms}ms");
        return StepResult.Continue;
    }

    private void Dismount(Scene scene, RunContext run)
    {
        _landings++;
        _game.Key(run, scene, "mount", 1150);
        _stage = Stage.Land;
        _until = run.NowMs + 1250;
        _deadline = run.NowMs + 6000;
        run.Status("egg.land");
    }

    private async ValueTask<StepResult> CheckReward(Frame frame, RunContext run, CancellationToken token)
    {
        _nextRead = frame.CapturedMs + 230;
        var receipt = await _reader.Reward(frame, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (!Usable(frame, run) || receipt.ChangedFrom(_before!) is not { } area) return StepResult.Continue;
        _closing = area == receipt.Center;
        var jpeg = EggReader.Evidence(frame, area);
        return Next(run, "egg.taken", jpeg);
    }

    public void Dispose()
    {
        _reader.Dispose();
        _game.Dispose();
    }
}
