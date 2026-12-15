using System.Threading;

namespace ApapNext.Core;

public sealed class RunEpochGuard
{
    private long _epoch = 1;

    public long Current => Volatile.Read(ref _epoch);

    public long Advance() => Interlocked.Increment(ref _epoch);

    public bool IsCurrent(long capturedEpoch) => capturedEpoch == Current;
}
