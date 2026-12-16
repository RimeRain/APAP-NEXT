using System.Threading.Channels;
using Microsoft.Data.Sqlite;

namespace APAPNext.Core.Storage;

// One reader owns the database during a route. Drain it before the run is finalized.
public sealed class DiscoveryWriter : IAsyncDisposable
{
    private readonly Channel<Discovery> queue;
    private readonly Task worker;
    private readonly Action<int, string> onLoss;
    private int dropped;

    public DiscoveryWriter(AppDb db, Action<int, string> onLoss, Action<Discovery>? saved = null)
    {
        this.onLoss = onLoss;
        queue = Channel.CreateBounded<Discovery>(64);
        worker = Task.Run(async () =>
        {
            await foreach (var hit in queue.Reader.ReadAllAsync())
            {
                try
                {
                    var row = db.SaveDiscovery(hit);
                    saved?.Invoke(row);
                }
                catch (Exception ex) when (ex is SqliteException or IOException)
                {
                    onLoss(Interlocked.Increment(ref dropped), ex.GetType().Name);
                }
            }
        });
    }

    public long Add(Discovery hit)
    {
        if (worker.IsFaulted || !queue.Writer.TryWrite(hit))
        {
            onLoss(Interlocked.Increment(ref dropped), "queue");
            return 0;
        }
        return 1;
    }

    public async ValueTask DisposeAsync()
    {
        queue.Writer.Complete();
        await worker.ConfigureAwait(false);
        if (dropped > 0) onLoss(dropped, "total");
    }
}
