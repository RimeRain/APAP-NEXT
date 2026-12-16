using System;
using ApapNext.Games.AzurPromilia;
using Xunit;

namespace ApapNext.Core.Tests;

public sealed class AzurPromiliaAlgorithmTests
{
    [Fact]
    public void AzurScreenGraph_RoutesFromWorldToMailAndDetoursDaily()
    {
        var g = AzurScreens.BuildDefaultGraph();
        var toMail = g.FindPath(AzurScreens.World, AzurScreens.Mail);
        Assert.NotNull(toMail);
        Assert.Equal(2, toMail!.Count);
        Assert.Equal("world_to_menu", toMail[0].Id);
        Assert.Equal("menu_to_mail", toMail[1].Id);

        g.RecordFailure("world_to_daily");
        var detourDaily = g.FindPath(AzurScreens.World, AzurScreens.DailyTasks);
        Assert.NotNull(detourDaily);
        Assert.Equal(2, detourDaily!.Count);
        Assert.Equal("world_to_menu", detourDaily[0].Id);
        Assert.Equal("menu_to_daily", detourDaily[1].Id);
    }

    [Fact]
    public void GridAStar_NavigatesAroundWallAndRejectsBlockedGoal()
    {
        // 6x6 grid with vertical wall at x=2, y=0..4 (gap at y=5)
        bool Walkable(int x, int y) => !(x == 2 && y <= 4);

        var path = GridAStar.FindPath(6, 6, Walkable, new GridCell(0, 0), new GridCell(4, 0));
        Assert.NotNull(path);
        Assert.Equal(new GridCell(0, 0), path![0]);
        Assert.Equal(new GridCell(4, 0), path[^1]);
        Assert.DoesNotContain(path, c => c.X == 2 && c.Y <= 4);

        // Fully closed wall
        var blocked = GridAStar.FindPath(6, 6, (x, _) => x != 2, new GridCell(0, 0), new GridCell(4, 0));
        Assert.Null(blocked);
    }

    [Fact]
    public void MinimapSteering_WrapsAngleAndDetectsArrival()
    {
        var arrived = MinimapSteering.Compute(10, 10, 0, 11, 10.5, arrivalRadius: 2.0);
        Assert.True(arrived.Arrived);
        Assert.False(arrived.MoveForward);

        // Facing +pi*0.9, target at -pi*0.9 -> shortest turn is +0.2*pi (positive, small)
        var steer = MinimapSteering.Compute(0, 0, Math.PI * 0.9, -10, -3.249, arrivalRadius: 1.0);
        Assert.False(steer.Arrived);
        Assert.True(Math.Abs(steer.TurnDeltaRad) < 0.7);
        Assert.True(steer.MoveForward);
    }

    [Fact]
    public void SproutValleyMapProjection_RoundTripsGridAndBigMap()
    {
        var grid = SproutValleyMapProjection.WorldToGrid(11.0, -44.0);
        Assert.Equal(new GridCell(1111, 1056), grid);
        var backWorld = SproutValleyMapProjection.GridToWorld(grid.X, grid.Y);
        Assert.Equal(11.0, backWorld.X, 4);
        Assert.Equal(-44.0, backWorld.Z, 4);

        var (px, py) = SproutValleyMapProjection.WorldToBigMapPx(0.0, 0.0);
        Assert.Equal(4096.0, px, 4);
        Assert.Equal(4096.0, py, 4);
        var fromPx = SproutValleyMapProjection.BigMapPxToWorld(px + 39.00952, py);
        Assert.InRange(fromPx.X, 9.9, 10.1);
    }

    [Fact]
    public void EstimateCenterArrowHeading_DetectsGoldenArrowTipDirection()
    {
        using var patch = new OpenCvSharp.Mat(64, 64, OpenCvSharp.MatType.CV_8UC3, new OpenCvSharp.Scalar(40, 60, 40));
        // Draw a golden arrowhead pointing North (+Z, -y in image -> +pi/2 rad)
        var pts = new[]
        {
            new OpenCvSharp.Point(32, 18),
            new OpenCvSharp.Point(25, 36),
            new OpenCvSharp.Point(32, 32),
            new OpenCvSharp.Point(39, 36)
        };
        OpenCvSharp.Cv2.FillConvexPoly(patch, pts, new OpenCvSharp.Scalar(40, 200, 240));
        var heading = PhaseCorrelateLocalizer.EstimateCenterArrowHeading(patch);
        Assert.NotNull(heading);
        Assert.InRange(Math.Abs(MinimapSteering.WrapAngle(heading!.Value - Math.PI / 2.0)), 0.0, 0.25);
    }

    [Fact]
    public void RouteValidator_AcceptsLongAerialPatrolSegmentsWhenConfigured()
    {
        var route001 = new[]
        {
            new Waypoint(-312.5, 1952.4, "pass"),
            new Waypoint(-786.3, 2165.0, "pass"),
            new Waypoint(-85.2, 2280.9, "pass"),
            new Waypoint(141.01, 1532.24, "pass"),
            new Waypoint(44.98, 1464.04, "pass"),
            new Waypoint(-714.5, 1555.0, "pass")
        };
        var res = RouteValidator.Validate(route001, maxSegmentDistance: 2500.0);
        Assert.True(res.IsValid);
    }

    [Fact]
    public void YawSensitivityLearner_SelfCalibratesWithinTwoTurns()
    {
        var learner = new YawSensitivityLearner();
        const double truePpd = 24.0;
        var h0 = 0.0;
        Assert.False(learner.ObserveHeading(h0, 1000));

        // Turn 1: +20 deg CCW -> negative mouseDx
        learner.RecordMouseDx((int)(-20.0 * truePpd), 1100);
        var h1 = 20.0 * Math.PI / 180.0;
        Assert.True(learner.ObserveHeading(h1, 1450));

        // Turn 2: +25 deg CCW -> negative mouseDx
        learner.RecordMouseDx((int)(-25.0 * truePpd), 1600);
        var h2 = 45.0 * Math.PI / 180.0;
        Assert.True(learner.ObserveHeading(h2, 1950));

        Assert.True(learner.IsCalibrated);
        Assert.InRange(learner.PixelsPerDegree, 21.5, 25.5);
    }

    [Fact]
    public void YawSensitivityLearner_RejectsOppositeSignTurn()
    {
        var learner = new YawSensitivityLearner();
        var initial = learner.PixelsPerDegree;
        learner.ObserveHeading(0.0, 1000);
        learner.RecordMouseDx(-300, 1100); // Expects CCW (+deg)
        // Observe CW (-20 deg) instead
        Assert.False(learner.ObserveHeading(-20.0 * Math.PI / 180.0, 1500));
        Assert.Equal(initial, learner.PixelsPerDegree);
        Assert.False(learner.IsCalibrated);
    }

    [Fact]
    public void MinimapSteering_ComputeAlongLeg_MergesBackTowardCorridor()
    {
        // Leg goes East from (0,0) to (500,0); player is offset North at (100, 60) facing East (0 rad).
        var cmd = MinimapSteering.ComputeAlongLeg(100.0, 60.0, 0.0, 0.0, 0.0, 500.0, 0.0, arrivalRadius: 12.0, lookaheadDistance: 45.0);
        Assert.False(cmd.Arrived);
        Assert.True(cmd.MoveForward);
        // Should steer South-East (negative TurnDeltaRad from East=0) toward (145, 0) rather than straight East.
        Assert.InRange(cmd.TurnDeltaRad, -1.2, -0.5);
    }

    [Fact]
    public void PhaseCorrelateLocalizer_RecoversShiftWithPhaseFAndSiftFallback()
    {
        using var refMap = new OpenCvSharp.Mat(512, 512, OpenCvSharp.MatType.CV_8UC3, new OpenCvSharp.Scalar(50, 80, 55));
        var rng = new Random(42);
        for (var i = 0; i < 180; i++)
        {
            var x = rng.Next(20, 492);
            var y = rng.Next(20, 492);
            var r = rng.Next(4, 18);
            var col = new OpenCvSharp.Scalar(rng.Next(40, 230), rng.Next(40, 230), rng.Next(40, 230));
            OpenCvSharp.Cv2.Circle(refMap, new OpenCvSharp.Point(x, y), r, col, -1);
            OpenCvSharp.Cv2.Rectangle(refMap, new OpenCvSharp.Rect(x - 6, y - 6, 12, 12), new OpenCvSharp.Scalar(220, 220, 220), 1);
        }

        using var loc = PhaseCorrelateLocalizer.CreateFromReferenceMat(refMap, scaleFromBigMap: 1.0, querySide: 167);
        const int trueCx = 262;
        const int trueCy = 248;
        const int priorCx = 250;
        const int priorCy = 256;
        using var patch = new OpenCvSharp.Mat(refMap, new OpenCvSharp.Rect(trueCx - 83, trueCy - 83, 167, 167)).Clone();

        var phaseFix = loc.LocateFromMinimapPatch(patch, priorCx, priorCy);
        Assert.True(phaseFix.Accepted);
        Assert.Equal("PhaseF", phaseFix.Backend);
        var (px, py) = loc.WorldToRefPixel(phaseFix.WorldX, phaseFix.WorldZ);
        Assert.InRange(px, trueCx - 1.5, trueCx + 1.5);
        Assert.InRange(py, trueCy - 1.5, trueCy + 1.5);

        // Force Level-2 SIFT fallback and verify coordinates are not swapped
        var siftFix = loc.LocateFromMinimapPatch(patch, priorCx, priorCy, maxShiftPx: 1.0, minResponse: 2.0);
        Assert.True(siftFix.Accepted);
        Assert.Equal("PhaseF:SiftFallback", siftFix.Backend);
        var (sx, sy) = loc.WorldToRefPixel(siftFix.WorldX, siftFix.WorldZ);
        Assert.InRange(sx, trueCx - 2.5, trueCx + 2.5);
        Assert.InRange(sy, trueCy - 2.5, trueCy + 2.5);
    }
}
