using System.Collections.Generic;
using ApapNext.Core;
using ApapNext.Games.AzurPromilia;
using Xunit;

namespace ApapNext.Core.Tests;

public sealed class RouteAndPoseTests
{
    [Fact]
    public void RouteTracker_PreservesBranchAndDoesNotSkipMandatoryAction()
    {
        var route = new List<Waypoint>
        {
            new(0, 0, "pass"),
            new(10, 0, "collect"),
            new(10, 10, "pass"),
            new(0, 10, "pass"),
            new(0, 0, "pass") // self-intersection near start
        };

        var tracker = new RouteTracker(route);
        // Even if measured position is close to waypoint 4 (0,0), must stay on segment 0->1
        var p1 = tracker.Project(9.5, 0.2, arrivalRadius: 1.5);
        Assert.True(p1.ReachedCurrentGoal);
        Assert.Equal(1, tracker.CurrentGoalIndex); // blocked until mandatory "collect" is completed

        tracker.MarkActionCompleted(1);
        var p2 = tracker.Project(9.5, 0.2, arrivalRadius: 1.5);
        Assert.Equal(2, tracker.CurrentGoalIndex);
    }

    [Fact]
    public void RouteTracker_StraightensPathWithoutCrossingObstacles()
    {
        var raw = new List<GridCell>
        {
            new(0, 0), new(1, 0), new(2, 0), new(2, 1), new(2, 2)
        };

        // No obstacle: should straighten directly from (0,0) to (2,2)
        var open = RouteTracker.StraightenPath(raw, (_, _) => true);
        Assert.Equal(2, open.Count);
        Assert.Equal(new GridCell(0, 0), open[0]);
        Assert.Equal(new GridCell(2, 2), open[1]);

        // Obstacle at (1,1): cannot cut diagonally, must keep corner
        var blocked = RouteTracker.StraightenPath(raw, (x, y) => !(x == 1 && y == 1));
        Assert.True(blocked.Count >= 3);
        Assert.Equal(new GridCell(2, 2), blocked[^1]);
    }

    [Fact]
    public void RouteTracker_ClampsShortPulseDuration()
    {
        Assert.Equal(0.5, RouteTracker.ComputeShortPulseSeconds(1.0, 4.0), 3);
        Assert.Equal(1.0, RouteTracker.ComputeShortPulseSeconds(4.0, 4.0), 3);
        Assert.Equal(1.5, RouteTracker.ComputeShortPulseSeconds(20.0, 4.0), 3);
    }

    [Fact]
    public void MinimapPoseTracker_ExpandsWindowAndTriggersBigMapRelocalization()
    {
        var tracker = new MinimapPoseTracker(baseRadiusMeters: 20, maxRadiusMeters: 80, minScore: 0.7, maxSpeedMps: 20, relocalizeThreshold: 3);
        tracker.SetBigMapAnchor(100, 100, 1000);

        // Normal step
        var ok = tracker.Update(new PoseObservation(105, 102, 0.85, 2000));
        Assert.True(ok.Accepted);
        Assert.False(ok.NeedsBigMapRelocalization);

        // Implausible jump (200m in 1s) rejected and expands search window
        var j1 = tracker.Update(new PoseObservation(305, 102, 0.90, 3000));
        Assert.False(j1.Accepted);
        Assert.True(j1.SearchRadiusMeters > 20);
        Assert.False(j1.NeedsBigMapRelocalization);

        // Consecutive low-score mismatches trigger bigmap relocalization at threshold 3
        var j2 = tracker.Update(new PoseObservation(106, 103, 0.30, 4000));
        Assert.False(j2.NeedsBigMapRelocalization);
        var j3 = tracker.Update(new PoseObservation(106, 103, 0.30, 5000));
        Assert.True(j3.NeedsBigMapRelocalization);
    }

    [Fact]
    public void MinimapPoseTracker_AnnularMaskExcludesCenterAndOuterRim()
    {
        var mask = MinimapPoseTracker.BuildAnnularMask(21, 21, innerRatio: 0.25, outerRatio: 0.85);
        Assert.Equal(0, mask[10 * 21 + 10]); // center arrow masked out
        Assert.Equal(0, mask[0]);            // outer corner masked out
        Assert.Equal(255, mask[10 * 21 + 16]); // mid-ring active
    }

    [Fact]
    public void RouteTracker_PlanGroundRoute_DetoursAroundTerrainObstacle()
    {
        var w = SproutValleyMapProjection.GridWidth;
        var h = SproutValleyMapProjection.GridHeight;
        var cells = new TerrainKind[w * h];
        System.Array.Fill(cells, TerrainKind.Ground);

        // Place vertical water wall at gridX = 1105 (worldX = 5) from gridY = 1095..1105
        for (var y = 1095; y <= 1105; y++)
            cells[y * w + 1105] = TerrainKind.Water;

        var terrain = new SproutValleyTerrainMap(w, h, cells);
        var anchors = new List<Waypoint> { new(0, 0, "pass"), new(10, 0, "collect") };
        var planned = RouteTracker.PlanGroundRoute(anchors, terrain);

        Assert.True(planned.Count >= 3); // must detour around wall, not straight 2-point segment
        Assert.Equal("collect", planned[^1].ActionTag);
        foreach (var wp in planned)
        {
            var c = SproutValleyMapProjection.WorldToGrid(wp.X, wp.Y);
            Assert.True(terrain.IsWalkable(c.X, c.Y));
        }
    }
}
