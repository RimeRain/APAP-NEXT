using Apap.Core;

namespace Apap.Plugins.Home;

internal sealed class MillOrder(int[] recipes)
{
    public static bool ValidMode(Job job) => !job.MillUntilEmpty ||
        job is { Plugin: "mill", Recipes.Length: > 0, Loop: false, IntervalSec: 0, Rounds: 1 };

    private int _index;
    private long? _firstGrayFrame;

    // A retry re-reads the current toggle; it never resets or replays either click.
    public static bool CanRefresh(int clicks, bool original) => clicks switch
    {
        0 or 2 => original,
        1 => !original,
        _ => false
    };

    public int? Current => _index < recipes.Length ? recipes[_index] : null;
    public int Completed => _index;
    public bool Drained(int free, bool ready) => Current == null && free == 4 && !ready;
    public void ResetEvidence() => _firstGrayFrame = null;

    public bool ConfirmGray(long frame, bool gray)
    {
        if (!gray || Current == null)
        {
            _firstGrayFrame = null;
            return false;
        }
        _firstGrayFrame ??= frame;
        if (_firstGrayFrame == frame) return false;
        Advance();
        return true;
    }

    public void Advance()
    {
        ResetEvidence();
        _index++;
    }
}
