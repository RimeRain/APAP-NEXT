using ApapNext.Core;

namespace ApapNext.Games.AzurPromilia;

public sealed record PatrolResumeAnchor(int WaypointIndex, double X, double Y, int Layer, long Epoch);

public sealed class CombatInterruptState
{
    private readonly RunEpochGuard _epochGuard;
    private PatrolResumeAnchor? _anchor;

    public bool InCombat { get; private set; }
    public long CombatEpoch { get; private set; }
    public PatrolResumeAnchor? PendingAnchor => _anchor;

    public CombatInterruptState(RunEpochGuard epochGuard) => _epochGuard = epochGuard;

    public void EnterCombat(int waypointIndex, double x, double y, int layer)
    {
        CombatEpoch = _epochGuard.Advance();
        InCombat = true;
        _anchor = new PatrolResumeAnchor(waypointIndex, x, y, layer, CombatEpoch);
    }

    public bool IsSteeringSampleValid(bool currentlyInCombat, long sampleEpoch) =>
        !currentlyInCombat && !InCombat && _epochGuard.IsCurrent(sampleEpoch);

    public bool TryExitCombat(long activeEpoch, double currentX, double currentY, double maxResumeDrift, out bool needsRelocate)
    {
        needsRelocate = false;
        if (!InCombat || activeEpoch != CombatEpoch || !_epochGuard.IsCurrent(activeEpoch))
            return false;

        InCombat = false;
        _epochGuard.Advance();

        if (_anchor is not null)
        {
            var drift = double.Hypot(currentX - _anchor.X, currentY - _anchor.Y);
            needsRelocate = drift > maxResumeDrift;
        }
        return true;
    }

    public void Clear()
    {
        InCombat = false;
        _anchor = null;
        _epochGuard.Advance();
    }
}
