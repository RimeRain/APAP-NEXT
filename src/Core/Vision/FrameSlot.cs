using System.Diagnostics;

namespace APAPNext.Core.Vision;

public sealed class FrameSnapshot
{
    public long ReceivedAt { get; } = Stopwatch.GetTimestamp();
    public ReadOnlyMemory<byte> Bgra { get; }
    public int Stride { get; }
    public Viewport Content { get; }

    // Ownership transfers to the snapshot. The producer must not recycle this array.
    public FrameSnapshot(byte[] bgra, int stride, Viewport content)
    {
        ArgumentNullException.ThrowIfNull(bgra);
        ArgumentNullException.ThrowIfNull(content);
        if (stride < 4L * (content.Left + (long)content.Width) ||
            bgra.Length % stride != 0 || bgra.Length / stride < content.Top + (long)content.Height)
            throw new ArgumentException("Invalid BGRA dimensions or viewport.", nameof(bgra));
        Bgra = bgra;
        Stride = stride;
        Content = content;
    }
}

public sealed class FrameSlot
{
    private FrameSnapshot? latest;

    public FrameSnapshot? Latest => Volatile.Read(ref latest);
    public void Publish(FrameSnapshot frame) => Interlocked.Exchange(ref latest,
        frame ?? throw new ArgumentNullException(nameof(frame)));
    public void Clear() => Interlocked.Exchange(ref latest, null);
}
