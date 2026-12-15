using System;
using System.Collections.Generic;

namespace ApapNext.Core;

public sealed record TaskQueueItem(string PluginId, bool Enabled = true);

public sealed record TaskQueueSnapshot(
    bool Active,
    int ActiveIndex,
    string? CurrentPluginId,
    int CompletedCount,
    int SkippedCount,
    int ConsecutiveCrashes,
    int CrashSkipThreshold,
    bool IsFinished,
    IReadOnlyList<TaskQueueItem> Items);

public sealed class TaskQueue
{
    private readonly List<TaskQueueItem> _items;
    public int CrashSkipThreshold { get; }
    public int ActiveIndex { get; private set; }
    public int CompletedCount { get; private set; }
    public int SkippedCount { get; private set; }
    public int ConsecutiveCrashes { get; private set; }

    public IReadOnlyList<TaskQueueItem> Items => _items;
    public bool IsFinished => ActiveIndex >= _items.Count;
    public string? CurrentPluginId => IsFinished ? null : _items[ActiveIndex].PluginId;

    public TaskQueue(IEnumerable<TaskQueueItem> items, int crashSkipThreshold = 3)
    {
        _items = new List<TaskQueueItem>(items ?? Array.Empty<TaskQueueItem>());
        CrashSkipThreshold = Math.Max(1, crashSkipThreshold);
        ActiveIndex = 0;
        AdvanceToNextEnabled();
    }

    public void NotifyProgress()
    {
        ConsecutiveCrashes = 0;
    }

    public void NotifyCompleted()
    {
        if (IsFinished) return;
        CompletedCount++;
        ConsecutiveCrashes = 0;
        ActiveIndex++;
        AdvanceToNextEnabled();
    }

    public bool NotifyCrash()
    {
        if (IsFinished) return false;
        ConsecutiveCrashes++;
        if (ConsecutiveCrashes < CrashSkipThreshold)
            return false;

        SkippedCount++;
        ConsecutiveCrashes = 0;
        ActiveIndex++;
        AdvanceToNextEnabled();
        return true;
    }

    public TaskQueueSnapshot Snapshot(bool active) => new(
        Active: active && !IsFinished,
        ActiveIndex: IsFinished ? -1 : ActiveIndex,
        CurrentPluginId: CurrentPluginId,
        CompletedCount: CompletedCount,
        SkippedCount: SkippedCount,
        ConsecutiveCrashes: ConsecutiveCrashes,
        CrashSkipThreshold: CrashSkipThreshold,
        IsFinished: IsFinished,
        Items: _items.ToArray());

    private void AdvanceToNextEnabled()
    {
        while (ActiveIndex < _items.Count &&
               (!_items[ActiveIndex].Enabled || string.IsNullOrWhiteSpace(_items[ActiveIndex].PluginId)))
        {
            ActiveIndex++;
        }
    }
}
