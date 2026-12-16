namespace APAPNext.Games.AzurPromilia.Flight;

public enum VerticalDirection { Up, Down }

public sealed class VerticalLedger
{
    public VerticalDirection Direction { get; private set; }
    public long TargetDurationMs { get; private set; }
    public long CompletedDurationMs { get; private set; }
    public long RemainingDurationMs => TargetDurationMs - CompletedDurationMs;
    public bool IsComplete => TargetDurationMs > 0 && RemainingDurationMs == 0;
    public long RelativeHoldMs { get; private set; }

    // 路线时长按标定速度编写。只在启动时换成实际毫秒，续接直接使用余额。
    public void Begin(VerticalDirection direction, int durationMs, FlightSpeedRef reference, int currentCruise)
    {
        if (RemainingDurationMs != 0) throw new InvalidOperationException("Unfinished vertical hold.");
        if (!Enum.IsDefined(direction)) throw new ArgumentOutOfRangeException(nameof(direction));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(durationMs);
        reference.Validate();
        if (currentCruise is < 300 or > 2500) throw new ArgumentOutOfRangeException(nameof(currentCruise));

        Direction = direction;
        TargetDurationMs = ((long)durationMs * reference.ObservedCruise + currentCruise - 1) / currentCruise;
        CompletedDurationMs = 0;
    }

    // 仅传入本次独立区间的实际经过量，不能跨中断补计墙钟时间。
    public void Tick(long elapsedMs, FlightPosture posture, bool executionConfirmed, bool obscured, bool interrupted)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(elapsedMs);
        if (posture != FlightPosture.Airborne || !executionConfirmed || obscured || interrupted) return;

        long credit = Math.Min(elapsedMs, RemainingDurationMs);
        CompletedDurationMs += credit;
        RelativeHoldMs += Direction == VerticalDirection.Up ? credit : -credit;
    }

    public void ResetOnTeleportLanding()
    {
        TargetDurationMs = CompletedDurationMs = RelativeHoldMs = 0;
    }
}
