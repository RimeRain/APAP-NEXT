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

        var (px, py) = SproutValleyMapProjection.WorldToBigMapPx(11.0, -44.0);
        Assert.Equal(4096.0, px, 4);
        Assert.Equal(4096.0, py, 4);
        var fromPx = SproutValleyMapProjection.BigMapPxToWorld(px + 39.00952, py);
        Assert.InRange(fromPx.X, 20.9, 21.1);
    }
}
