using APAPNext.Games.AzurPromilia.Flight;

namespace APAPNext.Games.AzurPromilia.Navigation;

public enum RecoveryStage { Recheck, CorrectLocally, Reanchor }

public sealed class RouteCursor
{
    private readonly RouteSchema route;
    private readonly VerticalLedger ledger = new();

    public int Index { get; private set; }
    public RouteStep? Current => Index < route.Steps.Length ? route.Steps[Index] : null;
    public int Stalls { get; private set; }
    public long RelativeHoldMs => ledger.RelativeHoldMs;
    public long RemainingDurationMs => ledger.RemainingDurationMs;

    public RouteCursor(RouteSchema route, string mapId, int maxLookahead)
    {
        route.Validate();
        if (route.MapId != mapId) throw new ArgumentException("Route map mismatch.", nameof(mapId));
        ArgumentOutOfRangeException.ThrowIfNegative(maxLookahead);
        this.route = route;
    }

    public void BeginHold(FlightSpeedRef reference, int currentCruise)
    {
        if (Current is not VerticalHold hold) throw new InvalidOperationException();
        ledger.Begin(hold.Direction, hold.DurationMs, reference, currentCruise);
    }

    public void TickHold(long elapsedMs, FlightPosture posture, bool executionConfirmed, bool obscured, bool interrupted)
    {
        if (Current is not VerticalHold || RemainingDurationMs == 0) throw new InvalidOperationException();
        long before = RemainingDurationMs;
        ledger.Tick(elapsedMs, posture, executionConfirmed, obscured, interrupted);
        if (RemainingDurationMs < before) ReportProgress();
        if (ledger.IsComplete) Index++;
    }

    // 非升降动作由调用方确认到达、落地、起飞或观测完成后推进。
    public void ConfirmCurrent()
    {
        if (Current is null or VerticalHold) throw new InvalidOperationException();
        if (Current is Teleport) ledger.ResetOnTeleportLanding();
        Index++;
        ReportProgress();
    }

    // 接回只验证当前目标的距离，不能用后续邻近点替代到达证据。
    public bool TryRejoin(string mapId, RoutePoint position, double maxDistance)
    {
        if (!position.IsValid || !double.IsFinite(maxDistance) || maxDistance < 0 || route.MapId != mapId
            || Current is not Movement current) return false;

        return double.Hypot(current.X - position.X, current.Y - position.Y) <= maxDistance;
    }

    // Explicit abandonment is separate from arrival, and never crosses an action barrier.
    public bool AbandonToAdjacent()
    {
        if (Stalls < 7 || Current is not Movement current ||
            route.Steps.ElementAtOrDefault(Index + 1)?.GetType() != current.GetType()) return false;
        Index++;
        ReportProgress();
        return true;
    }

    public void ReportProgress() => Stalls = 0;

    public RecoveryStage ReportStall()
    {
        if (Current is null) throw new InvalidOperationException();
        Stalls = Math.Min(Stalls + 1, 7);
        return Stalls switch
        {
            <= 2 => RecoveryStage.Recheck,
            <= 4 => RecoveryStage.CorrectLocally,
            _ => RecoveryStage.Reanchor
        };
    }

}
