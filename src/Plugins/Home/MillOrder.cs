namespace Apap.Plugins.Home;

internal sealed class MillOrder(int[] recipes)
{
    private int _index;
    private long? _firstGrayFrame;

    public int? Current => _index < recipes.Length ? recipes[_index] : null;

    public bool ConfirmGray(long frame, bool gray)
    {
        if (!gray || Current == null)
        {
            _firstGrayFrame = null;
            return false;
        }
        _firstGrayFrame ??= frame;
        if (_firstGrayFrame == frame) return false;
        _firstGrayFrame = null;
        _index++;
        return true;
    }
}
