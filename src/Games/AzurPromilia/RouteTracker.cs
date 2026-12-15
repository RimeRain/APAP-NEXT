using System;
using System.Collections.Generic;
using ApapNext.Core;

namespace ApapNext.Games.AzurPromilia;

public sealed record RouteProjectionResult(
    int SegmentIndex,
    double SegmentT,
    double ProjectedX,
    double ProjectedY,
    double CrossTrackError,
    double DistanceToNextWaypoint,
    bool ReachedCurrentGoal);

public sealed class RouteTracker
{
    private readonly IReadOnlyList<Waypoint> _waypoints;
    private readonly HashSet<int> _completedActionIndices = new();

    public int CurrentGoalIndex { get; private set; }
    public int Count => _waypoints.Count;

    public RouteTracker(IReadOnlyList<Waypoint> waypoints)
    {
        _waypoints = waypoints ?? Array.Empty<Waypoint>();
        CurrentGoalIndex = _waypoints.Count > 1 ? 1 : 0;
    }

    public void MarkActionCompleted(int waypointIndex) => _completedActionIndices.Add(waypointIndex);

    public bool HasPendingMandatoryAction(int waypointIndex)
    {
        if (waypointIndex < 0 || waypointIndex >= _waypoints.Count)
            return false;
        var tag = _waypoints[waypointIndex].ActionTag;
        if (string.IsNullOrWhiteSpace(tag) || string.Equals(tag, "pass", StringComparison.OrdinalIgnoreCase))
            return false;
        return !_completedActionIndices.Contains(waypointIndex);
    }

    /// <summary>
    /// Projects measured position onto a bounded local window of segments to preserve branch identity
    /// on self-intersecting or parallel roads, and refuses to skip uncompleted mandatory action waypoints.
    /// </summary>
    public RouteProjectionResult Project(
        double x,
        double y,
        double arrivalRadius = 3.0,
        int forwardWindow = 2)
    {
        if (_waypoints.Count == 0)
            return new RouteProjectionResult(0, 0, x, y, 0, 0, true);
        if (_waypoints.Count == 1)
        {
            var d = double.Hypot(_waypoints[0].X - x, _waypoints[0].Y - y);
            return new RouteProjectionResult(0, 0, _waypoints[0].X, _waypoints[0].Y, d, d, d <= arrivalRadius);
        }

        var minSeg = Math.Max(0, CurrentGoalIndex - 1);
        var maxSeg = Math.Min(_waypoints.Count - 2, minSeg + Math.Max(0, forwardWindow));

        // Never allow projection window to leap past an uncompleted mandatory action point
        for (var seg = minSeg; seg <= maxSeg; seg++)
        {
            if (HasPendingMandatoryAction(seg + 1))
            {
                maxSeg = seg;
                break;
            }
        }

        var bestSeg = minSeg;
        var bestT = 0.0;
        var bestPx = _waypoints[minSeg].X;
        var bestPy = _waypoints[minSeg].Y;
        var bestDist = double.MaxValue;

        for (var seg = minSeg; seg <= maxSeg; seg++)
        {
            var a = _waypoints[seg];
            var b = _waypoints[seg + 1];
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var lenSq = dx * dx + dy * dy;
            var t = lenSq > 1e-9
                ? Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / lenSq, 0.0, 1.0)
                : 0.0;
            var px = a.X + dx * t;
            var py = a.Y + dy * t;
            var dist = double.Hypot(x - px, y - py);
            if (dist < bestDist)
            {
                bestDist = dist;
                bestSeg = seg;
                bestT = t;
                bestPx = px;
                bestPy = py;
            }
        }

        if (bestSeg + 1 > CurrentGoalIndex)
            CurrentGoalIndex = bestSeg + 1;

        var goal = _waypoints[CurrentGoalIndex];
        var distToGoal = double.Hypot(goal.X - x, goal.Y - y);
        var reached = distToGoal <= arrivalRadius;

        if (reached && !HasPendingMandatoryAction(CurrentGoalIndex) && CurrentGoalIndex + 1 < _waypoints.Count)
            CurrentGoalIndex++;

        return new RouteProjectionResult(bestSeg, bestT, bestPx, bestPy, bestDist, distToGoal, reached);
    }

    /// <summary>
    /// Computes bounded forward pulse duration (0.5s-1.5s) for short-range precision positioning.
    /// </summary>
    public static double ComputeShortPulseSeconds(double remainingMeters, double measuredSpeedMps)
    {
        if (remainingMeters <= 0.1)
            return 0.0;
        var speed = measuredSpeedMps > 0.5 ? measuredSpeedMps : 4.0;
        return Math.Clamp(remainingMeters / speed, 0.5, 1.5);
    }

    /// <summary>
    /// Straightens a grid path by skipping intermediate nodes when the direct line of sight
    /// remains walkable (zero hard obstacles along the sampled chord).
    /// </summary>
    public static List<GridCell> StraightenPath(
        IReadOnlyList<GridCell> path,
        Func<int, int, bool> isWalkable)
    {
        var result = new List<GridCell>();
        if (path.Count == 0)
            return result;

        result.Add(path[0]);
        var anchor = 0;

        while (anchor < path.Count - 1)
        {
            var furthest = anchor + 1;
            for (var probe = path.Count - 1; probe > anchor + 1; probe--)
            {
                if (HasClearLineOfSight(path[anchor], path[probe], isWalkable))
                {
                    furthest = probe;
                    break;
                }
            }
            result.Add(path[furthest]);
            anchor = furthest;
        }

        return result;
    }

    private static bool HasClearLineOfSight(GridCell a, GridCell b, Func<int, int, bool> isWalkable)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var steps = Math.Max(Math.Abs(dx), Math.Abs(dy));
        if (steps == 0)
            return isWalkable(a.X, a.Y);

        for (var i = 0; i <= steps; i++)
        {
            var gx = (int)Math.Round(a.X + dx * (i / (double)steps));
            var gy = (int)Math.Round(a.Y + dy * (i / (double)steps));
            if (!isWalkable(gx, gy))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Plans a walkable ground route between world anchor waypoints using GridAStar and line-of-sight
    /// path straightening over SproutValleyTerrainMap. Preserves anchor tags and keeps direct gap if unreachable.
    /// </summary>
    public static List<Waypoint> PlanGroundRoute(
        IReadOnlyList<Waypoint> anchors,
        SproutValleyTerrainMap terrain)
    {
        var output = new List<Waypoint>();
        if (anchors.Count == 0)
            return output;
        if (anchors.Count == 1)
        {
            output.Add(anchors[0]);
            return output;
        }

        output.Add(anchors[0]);
        for (var i = 0; i < anchors.Count - 1; i++)
        {
            var startCell = SnapToWalkable(SproutValleyMapProjection.WorldToGrid(anchors[i].X, anchors[i].Y), terrain, 6);
            var goalCell = SnapToWalkable(SproutValleyMapProjection.WorldToGrid(anchors[i + 1].X, anchors[i + 1].Y), terrain, 6);
            var raw = GridAStar.FindPath(terrain.Width, terrain.Height, terrain.IsWalkable, startCell, goalCell);
            if (raw is { Count: > 1 })
            {
                var straight = StraightenPath(raw, terrain.IsWalkable);
                for (var k = 1; k < straight.Count; k++)
                {
                    var w = SproutValleyMapProjection.GridToWorld(straight[k].X, straight[k].Y);
                    var tag = k == straight.Count - 1 ? anchors[i + 1].ActionTag : "pass";
                    output.Add(new Waypoint(Math.Round(w.X, 1), Math.Round(w.Z, 1), tag));
                }
            }
            else
            {
                output.Add(anchors[i + 1]);
            }
        }
        return output;
    }

    private static GridCell SnapToWalkable(GridCell cell, SproutValleyTerrainMap terrain, int maxRadius)
    {
        if (terrain.IsWalkable(cell.X, cell.Y))
            return cell;
        for (var r = 1; r <= maxRadius; r++)
        {
            for (var dy = -r; dy <= r; dy++)
            {
                for (var dx = -r; dx <= r; dx++)
                {
                    var nx = Math.Clamp(cell.X + dx, 0, terrain.Width - 1);
                    var ny = Math.Clamp(cell.Y + dy, 0, terrain.Height - 1);
                    if (terrain.IsWalkable(nx, ny))
                        return new GridCell(nx, ny);
                }
            }
        }
        return cell;
    }
}
