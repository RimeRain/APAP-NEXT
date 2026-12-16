namespace APAPNext.Core.Engine;

// Coordinates are normalized to visible game content. The backend owns press and release.
public readonly record struct PointerDrag(double X, double Y, double Dx, double Dy)
{
    public const int Steps = 12;

    public (double X, double Y) At(int step)
    {
        if (step is < 0 or > Steps) throw new ArgumentOutOfRangeException(nameof(step));
        double t = (double)step / Steps;
        return (X + Dx * t, Y + Dy * t);
    }

    public static async Task RunAsync(Action press, Action<int> slide, Action release, CancellationToken ct)
    {
        await Task.Delay(45, ct).ConfigureAwait(false);
        press();
        try
        {
            await Task.Delay(85, ct).ConfigureAwait(false);
            for (int step = 1; step <= Steps; step++)
            {
                ct.ThrowIfCancellationRequested();
                slide(step);
                await Task.Delay(25, ct).ConfigureAwait(false);
            }
            await Task.Delay(75, ct).ConfigureAwait(false);
        }
        finally { release(); }
    }

    public static int Absolute(int pixel, int origin, int span)
    {
        long offset = (long)pixel - origin;
        if (offset < 0 || offset >= span) throw new ArgumentOutOfRangeException(nameof(pixel));
        return (int)((offset * 65536 + 32768) / span);
    }
}
