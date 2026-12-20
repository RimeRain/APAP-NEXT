using Apap.Core;

namespace Apap.Plugins.DailyChests;

public sealed record WalkKeyStep(string Binding, int DurationMs);

public sealed record WalkApproachSpec(WalkKeyStep[] Steps, int SettleAfterTeleportMs = 450, int FinalSettleMs = 300)
{
    public static string? NormalizeBinding(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "w" or "forward" => "forward",
        "s" or "backward" => "backward",
        "a" or "left" => "left",
        "d" or "right" => "right",
        _ => null
    };
}

internal enum WalkApproachActionKind { Wait, Release, TapDismount, HoldKey, Done }

internal readonly record struct WalkApproachAction(
    WalkApproachActionKind Kind, string Binding = "", int DurationMs = 0, int StepIndex = -1, bool StepStarted = false);

/// <summary>
/// Pure timing state machine for post-teleport grounded walk chains:
/// waits for mount HUD settle, dismounts via T only when mounted/flying, executes rolling Hold pulses
/// across InputLoop's 2000ms hold cap, then hands off to visual chest interaction.
/// </summary>
internal sealed class WalkApproachSequence
{
    private const int DismountTapMs = 60;
    private const int DismountSettleMs = 450;
    private const int DismountRetryMs = 1200;
    private const int StepGapMs = 80;
    private const int MaxHoldPulseMs = 500;
    private const int MaxDismountTries = 3;

    private readonly WalkApproachSpec _spec;
    private long _startedAt, _waitUntil, _dismountAt, _stepStartedAt;
    private int _dismountTries, _stepIndex;
    private bool _mountChecked, _stepActive, _finishing;

    public WalkApproachSequence(WalkApproachSpec spec, long nowMs)
    {
        _spec = spec;
        _startedAt = nowMs;
        _waitUntil = nowMs + spec.SettleAfterTeleportMs;
    }

    public int CurrentStepIndex => _stepIndex;

    public WalkApproachAction Step(long nowMs, bool mountedOrFlying)
    {
        if (nowMs < _waitUntil)
            return new(WalkApproachActionKind.Wait);

        if (!_mountChecked)
        {
            if (mountedOrFlying)
            {
                if (_dismountTries == 0 || (nowMs - _dismountAt >= DismountRetryMs && _dismountTries < MaxDismountTries))
                {
                    _dismountTries++;
                    _dismountAt = nowMs;
                    _waitUntil = nowMs + DismountSettleMs;
                    return new(WalkApproachActionKind.TapDismount, "T", DismountTapMs);
                }
                if (_dismountTries >= MaxDismountTries && nowMs - _dismountAt >= DismountRetryMs)
                    _mountChecked = true;
                else
                    return new(WalkApproachActionKind.Wait);
            }
            else
            {
                _mountChecked = true;
            }
        }

        if (_finishing)
            return new(WalkApproachActionKind.Done);

        if (_stepIndex >= _spec.Steps.Length)
        {
            _finishing = true;
            _waitUntil = nowMs + _spec.FinalSettleMs;
            return new(WalkApproachActionKind.Release);
        }

        var step = _spec.Steps[_stepIndex];
        bool started = false;
        if (!_stepActive)
        {
            _stepActive = true;
            _stepStartedAt = nowMs;
            started = true;
        }
        long elapsed = nowMs - _stepStartedAt;
        long remaining = step.DurationMs - elapsed;
        if (remaining <= 0)
        {
            _stepActive = false;
            int doneIdx = _stepIndex;
            _stepIndex++;
            if (_stepIndex >= _spec.Steps.Length)
            {
                _finishing = true;
                _waitUntil = nowMs + _spec.FinalSettleMs;
            }
            else
            {
                _waitUntil = nowMs + StepGapMs;
            }
            return new(WalkApproachActionKind.Release, step.Binding, 0, doneIdx);
        }

        int pulse = (int)Math.Clamp(remaining, 1, MaxHoldPulseMs);
        return new(WalkApproachActionKind.HoldKey, step.Binding, pulse, _stepIndex, started);
    }

    public long ElapsedMs(long nowMs) => nowMs - _startedAt;
}
