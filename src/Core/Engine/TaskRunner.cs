namespace APAPNext.Core.Engine;

/// <summary>One runner per window. The caller owns cancellation and awaits cleanup.</summary>
public sealed class TaskRunner
{
    private long sequence;
    private long active;

    public long? ActiveRunId => Volatile.Read(ref active) is var id && id != 0 ? id : null;

    public async Task RunAsync(Func<long, CancellationToken, Task> work, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(work);
        cancellation.ThrowIfCancellationRequested();
        var id = Interlocked.Increment(ref sequence);
        if (Interlocked.CompareExchange(ref active, id, 0) != 0)
            throw new InvalidOperationException("A task is already running on this window.");

        try
        {
            await Task.Run(() => work(id, cancellation), cancellation).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref active, 0);
        }
    }
}
