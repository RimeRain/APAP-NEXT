namespace APAPNext.Tasks;

// One route, one classifier owner. A busy scan drops the new request without queuing frames.
public sealed class ScanWorker
{
    private Task<(long Start, long End, double Z)?>? pending;
    private long last = -200;

    public bool Offer(long ms, Func<(long Start, long End, double Z)?> scan)
    {
        if (pending != null || ms - last < 200) return false;
        last = ms;
        pending = Task.Run(scan);
        return true;
    }

    public (long Start, long End, double Z)? Collect()
    {
        if (pending is not { IsCompleted: true } done) return null;
        pending = null;
        return done.GetAwaiter().GetResult();
    }

    public async Task DrainAsync()
    {
        if (pending is { } final)
        {
            pending = null;
            await final.ConfigureAwait(false);
        }
    }
}
