using System;

namespace ApapNext.Core;

public enum RecoveryLevel
{
    None = 0,
    SoftDismiss = 1,
    Reorient = 2,
    Relocate = 3,
    ProcessRestart = 4
}

public sealed class RecoveryLadder
{
    public string? CurrentStuckKey { get; private set; }
    public int ConsecutiveFailures { get; private set; }

    public RecoveryLevel Escalate(string stuckPointKey)
    {
        if (!string.Equals(CurrentStuckKey, stuckPointKey, StringComparison.Ordinal))
        {
            CurrentStuckKey = stuckPointKey;
            ConsecutiveFailures = 1;
        }
        else
        {
            ConsecutiveFailures++;
        }

        return ConsecutiveFailures switch
        {
            <= 2 => RecoveryLevel.SoftDismiss,
            <= 4 => RecoveryLevel.Reorient,
            <= 6 => RecoveryLevel.Relocate,
            _ => RecoveryLevel.ProcessRestart
        };
    }

    public void NotifyProgress()
    {
        CurrentStuckKey = null;
        ConsecutiveFailures = 0;
    }
}
