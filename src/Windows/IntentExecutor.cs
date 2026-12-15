using System;
using System.Threading;
using ApapNext.Core;

namespace ApapNext.Windows;

public sealed class IntentExecutor
{
    private readonly InputSender _input;
    private bool _movingForward;

    public IntentExecutor(InputSender input) => _input = input;

    public void ExecuteKeyTap(ushort vk, bool background = false, int holdMs = 35)
    {
        _input.KeyDown(vk, background);
        Thread.Sleep(Math.Clamp(holdMs, 10, 200));
        _input.KeyUp(vk, background);
    }

    public void ExecuteClick(double nx, double ny, bool background = false) =>
        _input.ClickNormalized(nx, ny, MouseButton.Left, background);

    public void ApplySteering(double turnDeltaRad, bool moveForward, ushort forwardKeyVk = 0x57, bool background = false)
    {
        if (Math.Abs(turnDeltaRad) > 0.08)
        {
            var dx = Math.Clamp((int)Math.Round(turnDeltaRad * 220.0), -180, 180);
            _input.MoveMouseRelative(dx, 0);
        }

        if (moveForward && !_movingForward)
        {
            _input.KeyDown(forwardKeyVk, background);
            _movingForward = true;
        }
        else if (!moveForward && _movingForward)
        {
            _input.KeyUp(forwardKeyVk, background);
            _movingForward = false;
        }
    }

    public void StopMovement(ushort forwardKeyVk = 0x57, bool background = false)
    {
        if (!_movingForward) return;
        _input.KeyUp(forwardKeyVk, background);
        _movingForward = false;
    }
}
