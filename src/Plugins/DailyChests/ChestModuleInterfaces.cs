using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Plugins.DailyChests;

/// <summary>
/// Native 4K visual perception engine (best.onnx YOLO + 4K 0-9 reward digits + 0.6s residual tracker + dual-green mount HUD).
/// </summary>
public interface IChestPerceptionEngine : IDisposable
{
    ChestPerceptionSnapshot Inspect(Frame frame, Scene scene, long nowMs);
    ValueTask<ChestPerceptionSnapshot> InspectAsync(
        Frame frame, Scene scene, long nowMs, CancellationToken cancel = default)
        => ValueTask.FromResult(Inspect(frame, scene, nowMs));
    void ResetForNewRun();
}

/// <summary>
/// Pure-logic chest/mimic/combat decision state machine (zero I/O, deterministic, 1:1 port of checkpoint_policy.py).
/// </summary>
public interface IChestCheckpointPolicy
{
    void Begin(ChestCheckpointSpec spec, long nowMs);
    ChestPolicyDecision Step(ChestCheckpointContext context, ChestPerceptionSnapshot snapshot);
    void Reset();
}

/// <summary>
/// Pure-logic Beijing 04:00 daily cycle ledger state (no direct disk I/O inside control loop per check-rules C6).
/// </summary>
public interface IDailyChestLedger
{
    DateOnly ResolveCycleDate(DateTimeOffset utcNow);
    bool IsCompletedForCycle(string chestId, DateOnly cycleDate);
    void RecordOutcome(string chestId, DateOnly cycleDate, ChestOutcome outcome, DateTimeOffset recordedAtUtc);
    IReadOnlyCollection<string> CompletedChestIds(DateOnly cycleDate);
}

/// <summary>
/// Strictly isolated viewpoint-to-flight-recovery controller.
/// Takes exclusive control after GroundTravel stops at a chest viewpoint, and yields back only after
/// flight state is restored (or teleport recovery is requested).
/// </summary>
public interface IChestHandoffController
{
    void Begin(ChestCheckpointSpec spec, WorldPoint arrivalPosition, long nowMs);
    ValueTask<HandoffStepResult> AdvanceAsync(
        Frame frame,
        Scene scene,
        WorldPoint currentPosition,
        RunContext run,
        CancellationToken cancel);
    void Reset();
}

/// <summary>
/// Multi-map 3D chest route planner producing teleport-bounded APAP-NEXT routes and bound viewpoint checkpoints.
/// Places all SegmentEndTeleport chests at segment tails so indoor/one-way spots exit cleanly via next teleport.
/// </summary>
public interface IChestRoutePlanner
{
    IReadOnlyList<PlannedChestSegment> BuildSegments(
        string mapId,
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        IReadOnlyCollection<string> completedChestIds);

    PlannedChestSegment? BuildRecoverySegment(
        string mapId,
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        WorldPoint teleportAnchor,
        IReadOnlyCollection<string> remainingChestIds);
}

public sealed record PlannedChestSegment(
    string SegmentId,
    Route Route,
    IReadOnlyDictionary<int, ChestCheckpointSpec> CheckpointsByWaypointIndex,
    IReadOnlyDictionary<int, CaveTouchdownResetSpec>? TouchdownResetsByWaypointIndex = null,
    double? DepartureLaunchLiftMeters = null,
    WalkApproachSpec? WalkApproach = null);
