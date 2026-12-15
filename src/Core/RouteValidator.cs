using System;
using System.Collections.Generic;

namespace ApapNext.Core;

public sealed record Waypoint(double X, double Y, string? ActionTag = null);

public sealed record RouteValidationResult(bool IsValid, double TotalLength, IReadOnlyList<string> Errors);

public static class RouteValidator
{
    public static RouteValidationResult Validate(IReadOnlyList<Waypoint>? waypoints, double maxSegmentDistance = 200.0)
    {
        var errors = new List<string>();
        if (waypoints is null || waypoints.Count == 0)
        {
            errors.Add("Route has no waypoints.");
            return new RouteValidationResult(false, 0.0, errors);
        }

        var totalLength = 0.0;
        for (var i = 0; i < waypoints.Count; i++)
        {
            var wp = waypoints[i];
            if (!double.IsFinite(wp.X) || !double.IsFinite(wp.Y))
            {
                errors.Add($"Waypoint {i} contains non-finite coordinates.");
                continue;
            }

            if (i > 0)
            {
                var prev = waypoints[i - 1];
                if (!double.IsFinite(prev.X) || !double.IsFinite(prev.Y))
                    continue;
                var dist = double.Hypot(wp.X - prev.X, wp.Y - prev.Y);
                if (dist > maxSegmentDistance)
                    errors.Add($"Segment {i - 1}->{i} exceeds max distance ({dist:F1} > {maxSegmentDistance:F1}).");
                totalLength += dist;
            }
        }

        return new RouteValidationResult(errors.Count == 0, totalLength, errors);
    }
}

