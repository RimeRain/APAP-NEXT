using Apap.Core;

namespace Apap.Plugins.DailyChests;

public enum ChestPhase
{
    Scan,
    Approach,
    Interact,
    AwaitReward,
    VerifyMimic,
    Combat,
    Terminal
}

public enum ChestIntent
{
    WaitNextFrame,
    NudgeWasd,
    PressF,
    DismountT,
    TurnYaw,
    AttackLmb,
    Finish
}

public enum ActionExecutionStatus
{
    Succeeded,
    Failed,
    Unknown
}

public enum ChestOutcomeStatus
{
    Empty,
    CollectedNormal,
    CollectedMimic,
    Review,
    Cancelled
}

public enum RecoveryHint
{
    InPlaceMounted,
    NearPointMounted,
    OffMountDrifted
}

public enum RewardKind
{
    None,
    Yuni,
    Essence,
    Both
}

public enum HandoffStage
{
    Idle,
    AdjustAltitudeAndSettle,
    SweepVisual,
    ApproachAndInteract,
    RecoverFlight,
    Complete
}

public enum ChestExitPolicy
{
    InPlaceTakeoff,
    SegmentEndTeleport
}

public readonly record struct ChestPoint3D(double X, double Y, double Z)
{
    public WorldPoint ToWorld2D() => new(X, Y);
}

public sealed record ChestCheckpointSpec(
    int WaypointIndex,
    string WaypointId,
    string ChestId,
    int SourceId,
    string MapId,
    ChestPoint3D ChestPosition,
    WorldPoint ViewpointPosition,
    double ViewpointAltitudeAboveChestMeters = 4.0,
    double ApproachRadiusMeters = 2.0,
    double MaxStaySeconds = 45.0,
    bool ForceApproach = false,
    ChestExitPolicy ExitPolicy = ChestExitPolicy.InPlaceTakeoff,
    bool IsReviewFlagged = false,
    string ReviewReason = "")
{
    public void Validate()
    {
        if (WaypointIndex < 0) throw new DataError("dailyChests.invalidSpec");
        if (string.IsNullOrWhiteSpace(WaypointId) || string.IsNullOrWhiteSpace(ChestId) || string.IsNullOrWhiteSpace(MapId))
            throw new DataError("dailyChests.invalidSpec");
        if (!double.IsFinite(ChestPosition.X) || !double.IsFinite(ChestPosition.Y) || !double.IsFinite(ChestPosition.Z))
            throw new DataError("dailyChests.invalidSpec");
        if (!double.IsFinite(ViewpointPosition.X) || !double.IsFinite(ViewpointPosition.Y))
            throw new DataError("dailyChests.invalidSpec");
        if (!double.IsFinite(ViewpointAltitudeAboveChestMeters) || ViewpointAltitudeAboveChestMeters is < -2.0 or > 12.0)
            throw new DataError("dailyChests.invalidSpec");
        if (!double.IsFinite(ApproachRadiusMeters) || ApproachRadiusMeters <= 0)
            throw new DataError("dailyChests.invalidSpec");
        if (!double.IsFinite(MaxStaySeconds) || MaxStaySeconds <= 0)
            throw new DataError("dailyChests.invalidSpec");
    }
}

public sealed record ChestDetectionBox(double CenterX, double CenterY, double Width, double Height, double Confidence)
{
    public bool IsValid =>
        double.IsFinite(CenterX) && double.IsFinite(CenterY) &&
        double.IsFinite(Width) && double.IsFinite(Height) &&
        double.IsFinite(Confidence) &&
        CenterX is >= 0 and <= 1 && CenterY is >= 0 and <= 1 &&
        Width >= 0 && Height >= 0 && Confidence is >= 0 and <= 1;
}

public sealed record RewardEvidence(
    RewardKind Kind = RewardKind.None,
    int? YuniAmount = null,
    int EssenceCount = 0,
    long? ConfirmedAtMs = null,
    string EvidenceSource = "")
{
    public bool HasEvidence()
    {
        bool hasYuni = YuniAmount is > 0;
        bool hasEssence = EssenceCount > 0;
        return Kind switch
        {
            RewardKind.Yuni => hasYuni,
            RewardKind.Essence => hasEssence,
            RewardKind.Both => hasYuni && hasEssence,
            _ => false
        };
    }

    public bool MeetsThreshold(int minSingleYuni)
    {
        if (minSingleYuni <= 0 || !HasEvidence()) return false;
        return EssenceCount > 0 || YuniAmount is { } y && y >= minSingleYuni;
    }
}

public sealed record ChestPerceptionSnapshot(
    long FrameSequence,
    long CapturedMs,
    int NativeWidth,
    int NativeHeight,
    bool InteractPromptVisible,
    bool? MountHudVisible,
    bool FlyingHudVisible,
    ChestDetectionBox? BestChest,
    ChestDetectionBox? BestMimic,
    ChestDetectionBox[] EnemyHpBars,
    RewardEvidence Reward);

public sealed record ActionReceipt(
    string ActionId,
    ChestIntent Intent,
    ActionExecutionStatus Status,
    long StartedMs,
    long EndedMs,
    string InterruptedReason = "");

public sealed record ChestCheckpointContext(
    string MapId,
    string SegmentId,
    string RouteId,
    int WaypointIndex,
    string WaypointId,
    string ChestId,
    WorldPoint CurrentPosition,
    double ElapsedSeconds,
    double? HeadingDeg = null,
    double? CameraDeg = null,
    bool? MountedHint = null,
    bool? FlyingHint = null,
    ActionReceipt? LastReceipt = null);

public sealed record ChestOutcome(
    ChestOutcomeStatus Status,
    RecoveryHint Recovery,
    string Reason = "",
    RewardEvidence? Reward = null,
    double ElapsedSeconds = 0,
    bool MimicTriggered = false,
    int? MinSingleYuniChecked = null)
{
    public bool IsCollected => Status is ChestOutcomeStatus.CollectedNormal or ChestOutcomeStatus.CollectedMimic;

    public void Validate()
    {
        if (!double.IsFinite(ElapsedSeconds) || ElapsedSeconds < 0)
            throw new DataError("dailyChests.invalidOutcome");
        if (!IsCollected) return;
        var reward = Reward ?? new RewardEvidence();
        if (!reward.HasEvidence())
            throw new DataError("dailyChests.rewardMissing");
        if (reward.EssenceCount == 0)
        {
            if (MinSingleYuniChecked is not > 0 || !reward.MeetsThreshold(MinSingleYuniChecked.Value))
                throw new DataError("dailyChests.rewardBelowThreshold");
        }
        else if (MinSingleYuniChecked is > 0 && !reward.MeetsThreshold(MinSingleYuniChecked.Value))
        {
            throw new DataError("dailyChests.rewardBelowThreshold");
        }
    }
}

public sealed record ChestPolicyDecision(
    ChestPhase Phase,
    ChestIntent Intent,
    string ActionId = "",
    string NudgeKey = "",
    double HoldSeconds = 0,
    double YawDeltaDeg = 0,
    double AttackBurstSeconds = 0,
    ChestOutcome? Outcome = null,
    string Note = "");

public sealed record HandoffStepResult(
    bool Finished,
    HandoffStage Stage,
    ChestOutcome? Outcome = null,
    bool FlightRestored = false,
    bool RequireTeleportRecovery = false,
    string StatusKey = "dailyChests.handoff");
