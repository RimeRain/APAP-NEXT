using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Plugins.DailyChests;

/// <summary>
/// Captures the exact in-combat Scene intercepted by GameSession so DailyChestsActivity can safely
/// forward it to IChestHandoffController during exclusive handoff without dispatching duplicate inputs.
/// </summary>
public sealed class DailyChestsCombatBridge
{
    private readonly Lock _gate = new();
    private bool _handoffActive;
    private Scene? _captured;

    public void SetHandoffActive(bool active)
    {
        lock (_gate)
        {
            _handoffActive = active;
            _captured = null;
        }
    }

    public void Clear()
    {
        lock (_gate) _captured = null;
    }

    /// <summary>Wired to GameSession's optional combat callback. Never returns an InputAction.</summary>
    public InputAction? OnGameSessionCombat(Scene scene)
    {
        lock (_gate)
        {
            if (_handoffActive) _captured = scene;
            else _captured = null;
        }
        return null;
    }

    public bool TryConsume(Frame frame, out Scene? scene)
    {
        lock (_gate)
        {
            var candidate = _captured;
            _captured = null;
            if (_handoffActive && candidate != null && candidate.FrameId == frame.Sequence)
            {
                scene = candidate;
                return true;
            }
            scene = null;
            return false;
        }
    }
}

/// <summary>
/// Isolated DailyChests activity: APAP-NEXT GroundTravel owns transit up to each chest viewpoint,
/// then hands exclusive control to IChestHandoffController, and re-observes before resuming transit.
/// </summary>
public sealed class DailyChestsActivity : IActivity
{
    public static readonly PluginSpec Spec = new(
        "daily-chests",
        "task.dailyChests",
        "0.1.0",
        ["rounds", "resume"],
        OutputField.Skipped);

    public static bool Accepts(Job job) => string.IsNullOrEmpty(job.RouteId) && !job.Loop;

    private enum Mode { Traveling, Handoff }

    private readonly GameSession _game;
    private readonly AtlasInfo _atlas;
    private readonly List<PlannedChestSegment> _segments;
    private readonly IChestHandoffController _handoff;
    private readonly IDailyChestLedger _ledger;
    private readonly IChestRoutePlanner? _planner;
    private readonly DailyChestsCombatBridge? _combatBridge;
    private readonly DateOnly _cycleDate;

    private int _segmentIndex;
    private int _waypointIndex;
    private GroundTravel? _travel;
    private bool _targetSet;
    private bool _continuous;
    private WorldPoint? _hint;
    private Mode _mode = Mode.Traveling;
    private ChestCheckpointSpec? _activeCheckpoint;
    private long _handoffCaptureId = -1;
    private int _completedChests;
    private int _skippedChests;

    public string Label => "task.dailyChests";
    public string MapId => _atlas.Id;
    public int RetryLimit => 0;
    public int Count { get; }

    public DailyChestsActivity(
        GameSession game,
        AtlasInfo atlas,
        IReadOnlyList<PlannedChestSegment> segments,
        IChestHandoffController handoff,
        IDailyChestLedger ledger,
        DateTimeOffset utcNow,
        IChestRoutePlanner? planner = null,
        DailyChestsCombatBridge? combatBridge = null)
    {
        _game = game;
        _atlas = atlas;
        _segments = segments as List<PlannedChestSegment> ?? [.. segments];
        _handoff = handoff;
        _ledger = ledger;
        _planner = planner;
        _combatBridge = combatBridge;
        _cycleDate = ledger.ResolveCycleDate(utcNow);
        Count = _segments.Sum(s => s.CheckpointsByWaypointIndex.Count);
    }

    public void Reset()
    {
        _game.Reset();
        _travel?.Reobserve();
        _handoff.Reset();
        _combatBridge?.SetHandoffActive(false);
        _mode = Mode.Traveling;
        _activeCheckpoint = null;
        _handoffCaptureId = -1;
        _continuous = false;
    }

    public async ValueTask<StepResult> AdvanceAsync(Frame? frame, RunContext run, CancellationToken cancel)
    {
        if (_game.Locator == null)
        {
            run.Fail("atlas.required");
            return StepResult.Unavailable;
        }
        if (_segments.Count == 0 || _segmentIndex >= _segments.Count)
            return Finish(run);

        var segment = _segments[_segmentIndex];
        _travel ??= new GroundTravel(_game, _atlas, segment.Route);

        if (_mode == Mode.Handoff)
        {
            if (frame is null)
            {
                _combatBridge?.Clear();
                return StepResult.Continue;
            }
            if (!_game.IsCurrent(frame) || (_handoffCaptureId >= 0 && frame.CaptureId != _handoffCaptureId))
            {
                _combatBridge?.Clear();
                return StepResult.Continue;
            }

            _combatBridge?.Clear();
            var scene = await _game.ObserveAsync(frame, run, cancel).ConfigureAwait(false);
            if (_game.BlockedReason is { } blocked)
            {
                _combatBridge?.SetHandoffActive(false);
                run.Fail(blocked);
                return _completedChests > 0 ? StepResult.Partial : StepResult.Unavailable;
            }

            // Forward intercepted combat Scene ONLY when it matches this exact frame sequence & capture.
            if (scene == null && (_combatBridge == null || !_combatBridge.TryConsume(frame, out scene)))
                return StepResult.Continue;
            if (scene == null) return StepResult.Continue;

            var pos = run.Live.Pose ?? _activeCheckpoint!.ViewpointPosition;
            var step = await _handoff.AdvanceAsync(frame, scene, pos, run, cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            run.Status(step.StatusKey);
            if (!step.Finished) return StepResult.Continue;

            if (step.Outcome is { } outcome)
            {
                outcome.Validate();
                if (outcome.Status is ChestOutcomeStatus.Empty or ChestOutcomeStatus.CollectedNormal or ChestOutcomeStatus.CollectedMimic)
                {
                    _ledger.RecordOutcome(_activeCheckpoint!.ChestId, _cycleDate, outcome, DateTimeOffset.UtcNow);
                    _completedChests++;
                }
                else
                {
                    _skippedChests++;
                }
            }

            // Clean handoff back to APAP-NEXT GroundTravel: reset continuity and force re-observation.
            var finishedCheckpoint = _activeCheckpoint!;
            _mode = Mode.Traveling;
            _activeCheckpoint = null;
            _handoffCaptureId = -1;
            _combatBridge?.SetHandoffActive(false);
            _handoff.Reset();

            if (finishedCheckpoint.ExitPolicy == ChestExitPolicy.SegmentEndTeleport)
            {
                // Segment-terminal chest (indoor/one-way): skip in-place takeoff and advance straight to next teleport segment.
                AdvanceSegment();
                return _segmentIndex >= _segments.Count ? Finish(run) : StepResult.Continue;
            }

            if (step.RequireTeleportRecovery)
            {
                // Unexpected mount-blocked fallback: re-plan remaining uncompleted chests from teleport anchor if possible.
                var remainingIds = RemainingUncompletedChestIds(segment, _waypointIndex + 1);
                if (remainingIds.Count > 0 && _planner != null && segment.Route.Points[0].Teleport is { } anchor)
                {
                    var recovery = _planner.BuildRecoverySegment(_atlas.Id, _atlas, _game.NavMesh, anchor, remainingIds);
                    if (recovery != null)
                        _segments.Insert(_segmentIndex + 1, recovery);
                    else
                        _skippedChests += remainingIds.Count;
                }
                else
                {
                    _skippedChests += remainingIds.Count;
                }
                AdvanceSegment();
                return _segmentIndex >= _segments.Count ? Finish(run) : StepResult.Continue;
            }

            _travel.Reobserve();
            _continuous = step.FlightRestored;
            _hint = run.Live.Pose;
            AdvanceWaypoint(run);
            return _segmentIndex >= _segments.Count ? Finish(run) : StepResult.Continue;
        }

        var point = segment.Route.Points[_waypointIndex];
        if (!_targetSet)
        {
            run.Update(run.Live with
            {
                GoalIndex = _completedChests + _skippedChests,
                Target = point.Position,
                Prediction = null,
                Rejoin = null,
                Status = "dailyChests.transit"
            });
            _travel.Target(_waypointIndex, _hint, _continuous, _waypointIndex + 1 == segment.Route.Points.Length);
            _targetSet = true;
        }

        var arrival = await _travel.AdvanceAsync(frame, run, cancel).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        if (arrival == Arrival.Approaching) return StepResult.Continue;
        if (arrival == Arrival.Unavailable)
        {
            // Fatal session-level block (e.g. session.blocked / nav.menuBlocked) must stop cleanly instead of cascading skips.
            if (_game.BlockedReason is not null)
                return _completedChests > 0 ? StepResult.Partial : StepResult.Unavailable;
            _skippedChests += RemainingCheckpointsInSegment(segment, _waypointIndex);
            AdvanceSegment();
            return _segmentIndex >= _segments.Count ? Finish(run) : StepResult.Continue;
        }

        if (arrival == Arrival.Confirmed &&
            segment.CheckpointsByWaypointIndex.TryGetValue(_waypointIndex, out var checkpoint) &&
            !_ledger.IsCompletedForCycle(checkpoint.ChestId, _cycleDate))
        {
            // GroundTravel stops here; isolated handoff controller takes exclusive control.
            checkpoint.Validate();
            run.Release();
            _activeCheckpoint = checkpoint;
            _handoffCaptureId = frame?.CaptureId ?? -1;
            _combatBridge?.SetHandoffActive(true);
            _handoff.Begin(checkpoint, run.Live.Pose ?? point.Position, run.NowMs);
            _mode = Mode.Handoff;
            run.Status("dailyChests.handoff");
            return StepResult.Continue;
        }

        _continuous = arrival == Arrival.Confirmed;
        if (_continuous) _hint = run.Live.Pose;
        AdvanceWaypoint(run);
        return _segmentIndex >= _segments.Count ? Finish(run) : StepResult.Continue;
    }

    private List<string> RemainingUncompletedChestIds(PlannedChestSegment segment, int fromWaypoint) =>
        segment.CheckpointsByWaypointIndex
            .Where(kv => kv.Key >= fromWaypoint && !_ledger.IsCompletedForCycle(kv.Value.ChestId, _cycleDate))
            .OrderBy(kv => kv.Key)
            .Select(kv => kv.Value.ChestId)
            .ToList();

    private void AdvanceWaypoint(RunContext run)
    {
        _waypointIndex++;
        _targetSet = false;
        run.Update(run.Live with { GoalIndex = _completedChests + _skippedChests, Target = null, Prediction = null, Rejoin = null });
        if (_waypointIndex >= _segments[_segmentIndex].Route.Points.Length)
            AdvanceSegment();
    }

    private void AdvanceSegment()
    {
        _segmentIndex++;
        _waypointIndex = 0;
        _travel = null;
        _targetSet = false;
        _continuous = false;
        _hint = null;
    }

    private static int RemainingCheckpointsInSegment(PlannedChestSegment segment, int fromWaypoint) =>
        segment.CheckpointsByWaypointIndex.Keys.Count(k => k >= fromWaypoint);

    private StepResult Finish(RunContext run)
    {
        run.Submit(Spec, OutputField.Skipped, _skippedChests);
        if (_skippedChests > 0) run.Warn("dailyChests.skipped");
        if (Count > 0 && _completedChests == 0 && _skippedChests > 0) return StepResult.Unavailable;
        return _skippedChests > 0 ? StepResult.Partial : StepResult.Done;
    }

    public void Dispose()
    {
        _combatBridge?.SetHandoffActive(false);
        _handoff.Reset();
        if (_handoff is IDisposable disposableHandoff)
            disposableHandoff.Dispose();
        _game.Dispose();
    }
}
