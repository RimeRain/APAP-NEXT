using System;
using System.Collections.Generic;

namespace ApapNext.Games.AzurPromilia;

public readonly record struct GridCell(int X, int Y);

public static class GridAStar
{
    private static readonly (int Dx, int Dy, double Cost)[] Neighbors =
    {
        (1, 0, 1.0), (-1, 0, 1.0), (0, 1, 1.0), (0, -1, 1.0),
        (1, 1, 1.41421356237), (1, -1, 1.41421356237),
        (-1, 1, 1.41421356237), (-1, -1, 1.41421356237)
    };

    public static IReadOnlyList<GridCell>? FindPath(
        int width,
        int height,
        Func<int, int, bool> isWalkable,
        GridCell start,
        GridCell goal)
    {
        if (!InBounds(start, width, height) || !InBounds(goal, width, height))
            return null;
        if (!isWalkable(start.X, start.Y) || !isWalkable(goal.X, goal.Y))
            return null;
        if (start == goal)
            return new[] { start };

        var gScore = new Dictionary<GridCell, double> { [start] = 0.0 };
        var cameFrom = new Dictionary<GridCell, GridCell>();
        var open = new PriorityQueue<GridCell, double>();
        open.Enqueue(start, Octile(start, goal));

        while (open.TryDequeue(out var current, out _))
        {
            if (current == goal)
                return ReconstructAndPrune(cameFrom, goal);

            var currentG = gScore[current];
            foreach (var (dx, dy, stepCost) in Neighbors)
            {
                var next = new GridCell(current.X + dx, current.Y + dy);
                if (!InBounds(next, width, height) || !isWalkable(next.X, next.Y))
                    continue;
                // Prevent diagonal corner cutting through obstacles
                if (dx != 0 && dy != 0 && (!isWalkable(current.X + dx, current.Y) || !isWalkable(current.X, current.Y + dy)))
                    continue;

                var tentativeG = currentG + stepCost;
                if (!gScore.TryGetValue(next, out var existingG) || tentativeG < existingG)
                {
                    cameFrom[next] = current;
                    gScore[next] = tentativeG;
                    open.Enqueue(next, tentativeG + Octile(next, goal));
                }
            }
        }

        return null;
    }

    private static bool InBounds(GridCell c, int w, int h) => c.X >= 0 && c.X < w && c.Y >= 0 && c.Y < h;

    private static double Octile(GridCell a, GridCell b)
    {
        var dx = Math.Abs(a.X - b.X);
        var dy = Math.Abs(a.Y - b.Y);
        return Math.Max(dx, dy) + (1.41421356237 - 1.0) * Math.Min(dx, dy);
    }

    private static IReadOnlyList<GridCell> ReconstructAndPrune(Dictionary<GridCell, GridCell> cameFrom, GridCell goal)
    {
        var raw = new List<GridCell> { goal };
        var cur = goal;
        while (cameFrom.TryGetValue(cur, out var prev))
        {
            raw.Add(prev);
            cur = prev;
        }
        raw.Reverse();
        if (raw.Count <= 2) return raw;

        var pruned = new List<GridCell> { raw[0] };
        for (var i = 1; i < raw.Count - 1; i++)
        {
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
