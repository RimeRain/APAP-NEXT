using System;
using System.Collections.Generic;
using System.Linq;

namespace ApapNext.Core;

public sealed record ScreenRule(string ScreenId, int Priority, Func<FramePacket, string?, bool> Predicate);

public sealed class ScreenClassifier
{
    private readonly List<ScreenRule> _rules = new();

    public void AddRule(string screenId, int priority, Func<FramePacket, string?, bool> predicate)
    {
        _rules.Add(new ScreenRule(screenId, priority, predicate));
        _rules.Sort((a, b) => b.Priority.CompareTo(a.Priority));
    }

    public string Classify(FramePacket? frame, string? observedText = null, string fallbackScreen = "Unknown")
    {
        if (frame is null)
            return fallbackScreen;

        foreach (var rule in _rules)
        {
            if (rule.Predicate(frame, observedText))
                return rule.ScreenId;
        }

        return fallbackScreen;
    }
}
