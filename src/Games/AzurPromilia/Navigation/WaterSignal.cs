namespace APAPNext.Games.AzurPromilia.Navigation;

// Loss of evidence cancels the current input immediately. Reacquisition never integrates the gap.
public sealed class WaterSignal(long startMs)
{
    public enum Decision { Wait, Move, Recheck, Timeout }
    private long? waitingSince = startMs;
    private long previousMs = -1;
    private double? previous;
    private int pauses;
    public string Reason { get; private set; } = "未收到新画面";

    public Decision Observe(long nowMs, long frameMs, HeadingVector? arrow, bool controls, bool moving)
    {
        if (waitingSince is long since && nowMs - since >= 1500) return Decision.Timeout;
        if (frameMs <= previousMs || nowMs - frameMs > 200)
            return Reject(nowMs, moving, frameMs <= previousMs ? "未收到新画面" : $"画面过期 {nowMs - frameMs} ms");
        bool gap = previousMs >= 0 && frameMs - previousMs > 200;
        previousMs = frameMs;
        if (gap) return Reject(nowMs, moving, "画面间隔超过 200 ms");
        if (!controls) return Reject(nowMs, moving, "未识别到飞行升降控件");
        if (arrow is not { Strength: >= .8 } || !double.IsFinite(arrow.Bearing))
            return Reject(nowMs, moving, arrow == null ? "箭头不可见或强度低于 0.70" : $"箭头强度 {arrow.Strength:F2} 低于 0.80");
        if (previous is double prior && Math.Abs(CameraCourse.Delta(arrow.Bearing, prior)) > (moving ? 40 : 8))
            return Reject(nowMs, moving, "箭头方向跳变");
        bool confirmed = previous != null;
        previous = arrow.Bearing;
        if (!confirmed) return Decision.Wait;
        waitingSince = null;
        return Decision.Move;
    }

    public Decision Reject(long nowMs, bool moving, string reason)
    {
        previous = null;
        Reason = reason;
        waitingSince ??= nowMs;
        if (moving && ++pauses >= 3) return Decision.Recheck;
        return nowMs - waitingSince >= 1500 ? Decision.Timeout : Decision.Wait;
    }
}
