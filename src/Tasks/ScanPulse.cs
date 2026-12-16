namespace APAPNext.Tasks;

// One sequence per patrol queue. Suspended intervals never accumulate catch-up taps.
public sealed class ScanPulse
{
    private long? last;
    private int next;

    public bool Settling(long frameMs) => last is long sent && frameMs - sent is >= 0 and <= 850;

    public async Task<char?> TryAsync(long nowMs, bool horizontal, Func<char, Task> tap)
    {
        if (!horizontal || last is long sent && nowMs - sent < 4500) return null;
        char key = "123"[next];
        await tap(key).ConfigureAwait(false);
        last = nowMs;
        next = (next + 1) % 3;
        return key;
    }
}
