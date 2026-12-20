namespace Apap.Games.AzurPromilia.Base;

internal static class TakeoffTiming
{
    public const int TapMs = 50;
    public const int HoldMs = 500;
    // Both executors count from key-down; leave 120 ms after release.
    public const int IntervalMs = TapMs + 120;
}
