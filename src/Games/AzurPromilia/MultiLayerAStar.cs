using System;
using System.Collections.Generic;

namespace ApapNext.Games.AzurPromilia;

public readonly record struct VoxelCell(int X, int Y, int Layer);

public sealed record LayerLink(
    VoxelCell From,
    VoxelCell To,
    double Cost = 1.5,
    bool Bidirectional = true,
    bool RequiresClearHeadroom = false);

public static class MultiLayerAStar
{
    private static readonly (int Dx, int Dy, double Cost)[] FlatNeighbors =
    {
        (1, 0, 1.0), (-1, 0, 1.0), (0, 1, 1.0), (0, -1, 1.0),
        (1, 1, 1.41421356237), (1, -1, 1.41421356237),
        (-1, 1, 1.41421356237), (-1, -1, 1.41421356237)
    };

    public static IReadOnlyList<VoxelCell>? FindPath(
        int width,
        int height,
        int layers,
        Func<int, int, int, bool> isWalkable,
        IReadOnlyList<LayerLink> links,
        VoxelCell start,
        VoxelCell goal,
        Func<int, int, int, bool>? hasClearHeadroom = null)
    {
        if (!InBounds(start, width, height, layers) || !InBounds(goal, width, height, layers))
            return null;
        if (!isWalkable(start.X, start.Y, start.Layer) || !isWalkable(goal.X, goal.Y, goal.Layer))
            return null;
        if (start == goal)
            return new[] { start };

        var linkMap = new Dictionary<VoxelCell, List<(VoxelCell To, double Cost, bool NeedHeadroom)>>();
        foreach (var link in links)
        {
            if (!InBounds(link.From, width, height, layers) || !InBounds(link.To, width, height, layers))
                continue;
            AddLink(linkMap, link.From, link.To, link.Cost, link.RequiresClearHeadroom);
            if (link.Bidirectional)
                AddLink(linkMap, link.To, link.From, link.Cost, link.RequiresClearHeadroom);
        }

        var gScore = new Dictionary<VoxelCell, double> { [start] = 0.0 };
        var cameFrom = new Dictionary<VoxelCell, VoxelCell>();
        var open = new PriorityQueue<VoxelCell, double>();
        open.Enqueue(start, Heuristic(start, goal));

        while (open.TryDequeue(out var current, out _))
        {
            if (current == goal)
                return ReconstructAndPrune(cameFrom, goal);

            var currentG = gScore[current];

            // 1. Same-layer 8-direction neighbors (no diagonal corner cutting)
            foreach (var (dx, dy, stepCost) in FlatNeighbors)
            {
                var next = new VoxelCell(current.X + dx, current.Y + dy, current.Layer);
                if (!InBounds(next, width, height, layers) || !isWalkable(next.X, next.Y, next.Layer))
                    continue;
                if (dx != 0 && dy != 0 &&
                    (!isWalkable(current.X + dx, current.Y, current.Layer) ||
                     !isWalkable(current.X, current.Y + dy, current.Layer)))
                    continue;

                Relax(current, next, currentG + stepCost, goal, gScore, cameFrom, open);
            }

            // 2. Explicit stairs / bridge / vertical transitions
            if (linkMap.TryGetValue(current, out var outLinks))
            {
                foreach (var (to, cost, needHeadroom) in outLinks)
                {
                    if (!isWalkable(to.X, to.Y, to.Layer))
                        continue;
                    if (needHeadroom && hasClearHeadroom is not null &&
                        (!hasClearHeadroom(current.X, current.Y, current.Layer) ||
                         !hasClearHeadroom(to.X, to.Y, to.Layer)))
                        continue;

                    Relax(current, to, currentG + Math.Max(0.1, cost), goal, gScore, cameFrom, open);
                }
            }
        }

        return null;
    }

    private static void AddLink(
        Dictionary<VoxelCell, List<(VoxelCell, double, bool)>> map,
        VoxelCell from, VoxelCell to, double cost, bool needHeadroom)
    {
        if (!map.TryGetValue(from, out var list))
        {
            list = new List<(VoxelCell, double, bool)>();
            map[from] = list;
        }
        list.Add((to, cost, needHeadroom));
    }

    private static void Relax(
        VoxelCell current,
        VoxelCell next,
        double tentativeG,
        VoxelCell goal,
        Dictionary<VoxelCell, double> gScore,
        Dictionary<VoxelCell, VoxelCell> cameFrom,
        PriorityQueue<VoxelCell, double> open)
    {
        if (!gScore.TryGetValue(next, out var existingG) || tentativeG < existingG)
        {
            cameFrom[next] = current;
            gScore[next] = tentativeG;
            open.Enqueue(next, tentativeG + Heuristic(next, goal));
        }
    }

    private static bool InBounds(VoxelCell c, int w, int h, int l) =>
        c.X >= 0 && c.X < w && c.Y >= 0 && c.Y < h && c.Layer >= 0 && c.Layer < l;

    private static double Heuristic(VoxelCell a, VoxelCell b)
    {
        var dx = Math.Abs(a.X - b.X);
        var dy = Math.Abs(a.Y - b.Y);
        var dz = Math.Abs(a.Layer - b.Layer) * 1.5;
        return Math.Max(dx, dy) + (1.41421356237 - 1.0) * Math.Min(dx, dy) + dz;
    }

    private static IReadOnlyList<VoxelCell> ReconstructAndPrune(Dictionary<VoxelCell, VoxelCell> cameFrom, VoxelCell goal)
    {
        var raw = new List<VoxelCell> { goal };
        var cur = goal;
        while (cameFrom.TryGetValue(cur, out var prev))
        {
            raw.Add(prev);
            cur = prev;
        }
        raw.Reverse();
        if (raw.Count <= 2) return raw;

        var pruned = new List<VoxelCell> { raw[0] };
        for (var i = 1; i < raw.Count - 1; i++)
        {
            // Never prune across layer transitions (stairs/bridges)
            if (raw[i].Layer != raw[i - 1].Layer || raw[i].Layer != raw[i + 1].Layer)
            {
                pruned.Add(raw[i]);
                continue;
            }
            var d1x = raw[i].X - raw[i - 1].X;
            var d1y = raw[i].Y - raw[i - 1].Y;
            var d2x = raw[i + 1].X - raw[i].X;
            var d2y = raw[i + 1].Y - raw[i].Y;
            if (d1x != d2x || d1y != d2y)
                pruned.Add(raw[i]);
        }
        pruned.Add(raw[^1]);
        return pruned;
    }
}
