namespace APAPNext.Core.Engine;

public interface IInputBackend
{
    bool IsHeld(ushort key);
    void KeyDown(ushort key, int maximumMs = 15000);
    void Sustain(ushort key);
    Task MouseTapAsync(bool middle, int holdMs, CancellationToken token);
    void KeyUp(ushort key);
    Task KeyTapAsync(ushort key, CancellationToken token, int holdMs = 45);
    void MoveMouseRelative(int dx, int dy);
    Task DragNormalizedAsync(PointerDrag drag, CancellationToken token);
    Task ClickMapAsync(double x, double y, CancellationToken token);
    void ClickNormalized(double x, double y, bool right = false);
    void ReleaseAll();
}
