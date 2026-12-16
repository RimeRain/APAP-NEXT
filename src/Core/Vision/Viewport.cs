namespace APAPNext.Core.Vision;

/// <summary>Visible content in frame pixels, excluding any black bars.</summary>
public sealed class Viewport
{
    public int Left { get; }
    public int Top { get; }
    public int Width { get; }
    public int Height { get; }

    public Viewport(int left, int top, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(left);
        ArgumentOutOfRangeException.ThrowIfNegative(top);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Left = left;
        Top = top;
        Width = width;
        Height = height;
    }

    public (int X, int Y) ToPixel(double x, double y) =>
        (checked(Left + Index(x, Width)), checked(Top + Index(y, Height)));

    private static int Index(double value, int size)
    {
        if (!(value >= 0 && value <= 1))
            throw new ArgumentOutOfRangeException(nameof(value));
        return Math.Min((int)(value * size), size - 1);
    }
}
