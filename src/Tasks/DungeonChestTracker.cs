namespace APAPNext.Tasks;

public sealed class DungeonChestTracker
{
    public readonly record struct Move(double TurnDeg = 0, int ForwardMs = 0, bool Stop = false);
    private long readyAt, lastObservation = -1;

    // Positive dx turns right. Caller supplies fresh capture time and an optional OCR distance.
    // Each nonzero command is a single pulse, followed by 250 ms for the camera to settle.
    public Move Observe(long atMs, double dxPixels, int viewportWidth, double? distanceMeters = null,
        bool interactionVisible = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(atMs);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(viewportWidth);
        if (!(Math.Abs(dxPixels) <= viewportWidth / 2.0)) throw new ArgumentOutOfRangeException(nameof(dxPixels));
        if (distanceMeters is double d && (!double.IsFinite(d) || d < 0))
            throw new ArgumentOutOfRangeException(nameof(distanceMeters));
        if (atMs <= lastObservation) return default;
        lastObservation = atMs;
        if (interactionVisible || distanceMeters <= 1)
        {
            readyAt = atMs + 250;
            return new(Stop: true);
        }
        if (atMs < readyAt) return default;
        double error = dxPixels / viewportWidth;
        readyAt = atMs + 250;
        if (Math.Abs(error) > 0.03) return new(TurnDeg: Math.Clamp(error * 60, -18, 18));
        int pulse = (int)Math.Clamp(((distanceMeters ?? 2) - 1) * 200, 400, 1200);
        readyAt += pulse;
        return new(ForwardMs: pulse);
    }
}
