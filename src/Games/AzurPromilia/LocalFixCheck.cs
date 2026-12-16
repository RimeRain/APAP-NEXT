using System.Diagnostics;

namespace APAPNext.Games.AzurPromilia;

public sealed class LocalFixCheck
{
    private long? previous;
    private int lastX, lastY;

    // Coordinates are in search-atlas pixels. Never use an unconfirmed peak as the search origin.
    public bool Accept(long stamp, int x, int y, int dx, int dy, double score, double margin)
    {
        bool continuous = previous is long then && stamp > then &&
            Stopwatch.GetElapsedTime(then, stamp).TotalMilliseconds <= 500 &&
            double.Hypot(x - lastX, y - lastY) <= 6;
        previous = null;
        double distance = double.Hypot(dx, dy);
        if (!(score >= .4 && margin >= .055) || distance > 48) return false;
        bool strong = score >= .80 && distance <= 10;
        if (strong)
        {
            previous = stamp;
            lastX = x;
            lastY = y;
        }
        return margin >= .08 || strong && continuous;
    }
}


// Count accepted captures on the tracking thread, never polls of the same frame.
public sealed class FixStability
{
    private long first, last;
    private int count;
    public void Reset() => count = 0;

    public bool Add(long stamp)
    {
        if (count > 0 && stamp <= last) return false;
        if (count == 0 || Stopwatch.GetElapsedTime(last, stamp).TotalMilliseconds > 200)
        {
            first = stamp;
            count = 0;
        }
        last = stamp;
        return ++count >= 4 && Stopwatch.GetElapsedTime(first, stamp).TotalMilliseconds >= 200;
    }
}
