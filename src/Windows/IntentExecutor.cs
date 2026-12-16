using System;
using System.Runtime.InteropServices;
using System.Threading;
using ApapNext.Core;

namespace ApapNext.Windows;

public sealed class IntentExecutor
{
    private const ushort VkShift = 0x10;
    private const ushort VkCtrl = 0x11;
    private const ushort VkSpace = 0x20;
    private const ushort VkW = 0x57;
    private const ushort VkT = 0x54;
    private const int TurnSteps = 4;
    private const uint SpiGetMouse = 0x0003;
    private const uint SpiSetMouse = 0x0004;

    private readonly InputSender _input;
    private bool _movingForward;
    private bool _sprinting;
    private long _lastYawTickMs;
    private int _committedTurnSign;

    public IntentExecutor(InputSender input) => _input = input;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, int[] pvParam, uint fWinIni);

    public void ExecuteKeyTap(ushort vk, bool background = false, int holdMs = 35)
    {
        _input.KeyDown(vk, background);
        Thread.Sleep(Math.Clamp(holdMs, 10, 200));
        _input.KeyUp(vk, background);
    }

    public void ExecuteClick(double nx, double ny, bool background = false) =>
        _input.ClickNormalized(nx, ny, MouseButton.Left, background);

    public void ExecuteTakeoffAndAscend(double ascendSeconds = 2.14, bool background = false)
    {
        StopMovement(VkW, background);
        // Double-tap Space then hold 500ms to mount & take off (matches v91 flight.takeoff)
        for (var i = 0; i < 2; i++)
        {
            _input.KeyDown(VkSpace, background);
            Thread.Sleep(50);
            _input.KeyUp(VkSpace, background);
            Thread.Sleep(120);
        }
        _input.KeyDown(VkSpace, background);
        Thread.Sleep(500);
        _input.KeyUp(VkSpace, background);
        if (ascendSeconds > 0.05)
        {
            Thread.Sleep(80);
            Ascend(ascendSeconds, background);
        }
    }

    public void Ascend(double seconds, bool background = false)
    {
        var ms = (int)Math.Clamp(seconds * 1000.0, 40, 15000);
        _input.KeyDown(VkSpace, background);
        Thread.Sleep(ms);
        _input.KeyUp(VkSpace, background);
    }

    public void Descend(double seconds, bool background = false)
    {
        var ms = (int)Math.Clamp(seconds * 1000.0, 40, 15000);
        _input.KeyDown(VkCtrl, background);
        Thread.Sleep(ms);
        _input.KeyUp(VkCtrl, background);
    }

    public void Dismount(bool background = false)
    {
        StopMovement(VkW, background);
        ExecuteKeyTap(VkT, background, holdMs: 80);
    }

    public int ApplySteering(
        double turnDeltaRad,
        bool moveForward,
        ushort forwardKeyVk = VkW,
        bool background = false,
        bool sprint = false,
        double verticalDeltaSec = 0.0,
        double pixelsPerDegree = 12.0)
    {
        // Hold W before/during yaw so the character arrow follows the camera direction.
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

        var appliedDx = 0;
        var nowMs = Environment.TickCount64;
        var effectiveTurnRad = turnDeltaRad;
        if (Math.Abs(effectiveTurnRad) > 2.35)
        {
            if (_committedTurnSign == 0)
                _committedTurnSign = effectiveTurnRad >= 0 ? 1 : -1;
            effectiveTurnRad = _committedTurnSign * Math.Abs(effectiveTurnRad);
        }
        else if (Math.Abs(effectiveTurnRad) > 1.75 && _committedTurnSign != 0)
        {
            effectiveTurnRad = _committedTurnSign * Math.Abs(effectiveTurnRad);
        }
        else if (Math.Abs(effectiveTurnRad) <= 1.75)
        {
            _committedTurnSign = 0;
        }

        if (Math.Abs(effectiveTurnRad) > 0.07 && nowMs - _lastYawTickMs >= 350)
        {
            // Uses self-learned pixelsPerDegree with damped gain (0.65 normal / 0.85 large turn) to prevent overshoot sway.
            var gain = Math.Abs(effectiveTurnRad) > 0.78 ? 0.85 : 0.65;
            var pxPerRad = Math.Clamp(pixelsPerDegree, 3.0, 80.0) * (180.0 / Math.PI);
            var totalDx = Math.Clamp((int)Math.Round(-effectiveTurnRad * gain * pxPerRad), -320, 320);
            if (totalDx != 0)
            {
                SendSmoothMouseYaw(totalDx);
                _lastYawTickMs = nowMs;
                appliedDx = totalDx;
            }
        }

        var wantSprint = moveForward && sprint;
        if (wantSprint && !_sprinting)
        {
            _input.KeyDown(VkShift, background);
            _sprinting = true;
        }
        else if (!wantSprint && _sprinting)
        {
            _input.KeyUp(VkShift, background);
            _sprinting = false;
        }

        if (verticalDeltaSec > 0.03)
            Ascend(Math.Min(verticalDeltaSec, 0.35), background);
        else if (verticalDeltaSec < -0.03)
            Descend(Math.Min(-verticalDeltaSec, 0.35), background);

        return appliedDx;
    }

    public void StopMovement(ushort forwardKeyVk = VkW, bool background = false)
    {
        if (_sprinting)
        {
            _input.KeyUp(VkShift, background);
            _sprinting = false;
        }
        if (_movingForward)
        {
            _input.KeyUp(forwardKeyVk, background);
            _movingForward = false;
        }
        _input.KeyUp(VkSpace, background);
        _input.KeyUp(VkCtrl, background);
        _committedTurnSign = 0;
    }

    private void SendSmoothMouseYaw(int totalDx)
    {
        var saved = new int[3];
        var adjusted = false;
        try
        {
            if (SystemParametersInfoW(SpiGetMouse, 0, saved, 0) && saved[2] != 0)
                adjusted = SystemParametersInfoW(SpiSetMouse, 0, new[] { 0, 0, 0 }, 0);

            var steps = Math.Abs(totalDx) < TurnSteps ? 1 : TurnSteps;
            var sent = 0;
            for (var i = 0; i < steps; i++)
            {
                var remaining = totalDx - sent;
                var part = i == steps - 1 ? remaining : totalDx / steps;
                if (part != 0)
                {
                    _input.MoveMouseRelative(part, 0);
                    sent += part;
                }
                if (i < steps - 1)
                    Thread.Sleep(2);
            }
        }
        finally
        {
            if (adjusted)
                SystemParametersInfoW(SpiSetMouse, 0, saved, 0);
        }
    }
}
