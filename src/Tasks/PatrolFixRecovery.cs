using APAPNext.Games.AzurPromilia.Navigation;

namespace APAPNext.Tasks;

public sealed class FixTimeout(bool duringCalibration = false, bool unstableCourse = false, string? detail = null) : TimeoutException(detail ?? (unstableCourse
    ? "直行位移或箭头未稳定，已耗尽航点恢复次数" : duringCalibration
    ? "镜头校正期间未收到新定位" : "定位或镜头未就绪，请重新标定"))
{
    public bool DuringCalibration { get; } = duringCalibration;
}

// Budget belongs to the current route step, including timeouts inside camera calibration.
public sealed class PatrolFixRecovery
{
    public static bool CanResumeFlight(bool stable, bool failedCalibration, double? camera) =>
        stable && (!failedCalibration || camera is double angle && double.IsFinite(angle));

    public static bool WithinGoal(Movement? movement, double x, double y) =>
        movement is FlyWaypoint goal && double.Hypot(goal.X - x, goal.Y - y) <= goal.ArrivalRadius;

    public static bool CanCalibrate(Movement movement, bool airborne) => (movement is FlyWaypoint) == airborne;

    private long? start, previous;
    public bool LandingReady(long frameMs, long elapsedMs, bool ready)
    {
        if (!ready || previous is long last && (frameMs <= last || frameMs - last > 750))
            start = null;
        previous = frameMs;
        if (!ready) return false;
        start ??= frameMs;
        return frameMs - start.Value >= 2000 && elapsedMs >= 6000;
    }

    private int clearFrames;
    public bool ConfirmHud(bool fresh, bool blocked, bool knownPosture)
    {
        clearFrames = fresh && !blocked && knownPosture ? clearFrames + 1 : 0;
        return clearFrames >= 2;
    }

    private int index = -1;
    private int anchors;
    private bool retried;

    public async Task<T> ReadAsync<T>(int step, Func<CancellationToken, Task<T>> read, Action release,
        Func<CancellationToken, Task> reanchor, Action<string> phase, CancellationToken token)
    {
        if (step != index)
        {
            index = step;
            anchors = 0;
            retried = false;
        }
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return await read(token); }
            catch (FixTimeout timeout)
            {
                release();
                token.ThrowIfCancellationRequested();
                if (timeout.DuringCalibration && !retried)
                {
                    // Return to the normal fix wait with no key held. Never extend the W lease.
                    retried = true;
                    phase("镜头校正中断，等待定位恢复");
                    continue;
                }
                if (anchors >= 2) throw;
                while (true)
                {
                    phase($"航点 {step + 1} 定位中断，重新标定 {++anchors}/2");
                    try { await reanchor(token); break; }
                    catch (FixTimeout) when (anchors < 2)
                    {
                        // The map closed, but no local fix followed. Retain the same step and retry once.
                        release();
                        token.ThrowIfCancellationRequested();
                    }
                }
            }
        }
    }
}
