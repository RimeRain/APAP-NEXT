using System;
using System.Collections.Generic;

namespace ApapNext.Core;

public sealed record ScreenTransition(
    string Id,
    string FromScreen,
    string ToScreen,
    double Cost = 1.0,
    bool Reversible = true,
    bool ConsumesResource = false);

public sealed class ScreenGraph
{
    private readonly Dictionary<string, List<ScreenTransition>> _outgoing = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _failures = new(StringComparer.Ordinal);

    public void AddTransition(ScreenTransition transition)
    {
        if (!_outgoing.TryGetValue(transition.FromScreen, out var list))
        {
            list = new List<ScreenTransition>();
            _outgoing[transition.FromScreen] = list;
        }
        list.Add(transition);
    }

    public void RecordFailure(string transitionId)
    {
        _failures.TryGetValue(transitionId, out var count);
        _failures[transitionId] = count + 1;
    }

    public void ResetFailure(string transitionId) => _failures.Remove(transitionId);
    public void ResetAllFailures() => _failures.Clear();

    public IReadOnlyList<ScreenTransition>? FindPath(
        string startScreen,
        string targetScreen,
        bool allowResourceConsumption = false,
        double failurePenaltyWeight = 10.0)
    {
        if (string.Equals(startScreen, targetScreen, StringComparison.Ordinal))
            return Array.Empty<ScreenTransition>();

        var dist = new Dictionary<string, double>(StringComparer.Ordinal) { [startScreen] = 0.0 };
        var prev = new Dictionary<string, ScreenTransition>(StringComparer.Ordinal);
        var pq = new PriorityQueue<string, double>();
        pq.Enqueue(startScreen, 0.0);

        while (pq.TryDequeue(out var current, out var currentDist))
        {
            if (currentDist > dist[current])
                continue;
            if (string.Equals(current, targetScreen, StringComparison.Ordinal))
                break;
            if (!_outgoing.TryGetValue(current, out var edges))
                continue;

            foreach (var edge in edges)
            {
                if (edge.ConsumesResource && !allowResourceConsumption)
                    continue;
                _failures.TryGetValue(edge.Id, out var fails);
                var weight = Math.Max(0.01, edge.Cost) + fails * failurePenaltyWeight;
                var nextDist = currentDist + weight;
                if (!dist.TryGetValue(edge.ToScreen, out var existing) || nextDist < existing)
                {
                    dist[edge.ToScreen] = nextDist;
                    prev[edge.ToScreen] = edge;
                    pq.Enqueue(edge.ToScreen, nextDist);
                }
            }
        }

        if (!prev.ContainsKey(targetScreen))
            return null;

        var path = new List<ScreenTransition>();
        var cursor = targetScreen;
        while (!string.Equals(cursor, startScreen, StringComparison.Ordinal))
        {
            var step = prev[cursor];
            path.Add(step);
            cursor = step.FromScreen;
        }
        path.Reverse();
        return path;
    }
}
