using System.Threading;

namespace ApapNext.Core;

public sealed record FramePacket(
    long Sequence,
    long TimestampTicks,
    int Width,
    int Height,
    byte[] BgraBuffer);

public sealed class FrameSlot
{
    private FramePacket? _latest;
    private long _sequence;

    public FramePacket? Latest => Volatile.Read(ref _latest);
    public long Sequence => Volatile.Read(ref _sequence);

    public FramePacket Publish(int width, int height, byte[] bgraBuffer, long timestampTicks)
    {
        var seq = Interlocked.Increment(ref _sequence);
        var packet = new FramePacket(seq, timestampTicks, width, height, bgraBuffer);
        Interlocked.Exchange(ref _latest, packet);
        return packet;
    }

    public void Clear() => Interlocked.Exchange(ref _latest, null);
}
