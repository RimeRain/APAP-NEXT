using ApapNext.Core;
using ApapNext.Games.AzurPromilia;
using Xunit;

namespace ApapNext.Core.Tests;

public sealed class NavigationAndCombatTests
{
    [Fact]
    public void MultiLayerAStar_RoutesAcrossStairsAndRespectsHeadroom()
    {
        // 5x5x2 grid: Layer 0 is blocked at x=2 (cliff), Layer 1 is a bridge only along y=2 (x=1..3)
        bool Walkable(int x, int y, int layer) => layer switch
        {
            0 => x != 2,
            1 => y == 2 && x >= 1 && x <= 3,
            _ => false
        };

        var links = new[]
        {
            new LayerLink(new VoxelCell(1, 2, 0), new VoxelCell(1, 2, 1), Cost: 1.2, Bidirectional: true, RequiresClearHeadroom: true),
            new LayerLink(new VoxelCell(3, 2, 1), new VoxelCell(3, 2, 0), Cost: 1.2, Bidirectional: true, RequiresClearHeadroom: false)
        };

        var path = MultiLayerAStar.FindPath(
            5, 5, 2, Walkable, links,
            new VoxelCell(0, 2, 0),
            new VoxelCell(4, 2, 0),
            hasClearHeadroom: (_, _, _) => true);

        Assert.NotNull(path);
        Assert.Contains(path!, c => c.Layer == 1);
        Assert.Equal(new VoxelCell(4, 2, 0), path![^1]);

        // Blocked headroom prevents using takeoff/stair link
        var blocked = MultiLayerAStar.FindPath(
            5, 5, 2, Walkable, links,
            new VoxelCell(0, 2, 0),
            new VoxelCell(4, 2, 0),
            hasClearHeadroom: (x, y, l) => !(x == 1 && y == 2 && l == 0));

        Assert.Null(blocked);
    }

    [Fact]
    public void RunEpochGuard_And_CombatInterruptState_IsolateStaleSamples()
    {
        var guard = new RunEpochGuard();
        var combat = new CombatInterruptState(guard);

        var preCombatEpoch = guard.Current;
        Assert.True(combat.IsSteeringSampleValid(currentlyInCombat: false, preCombatEpoch));

        combat.EnterCombat(waypointIndex: 3, x: 100.0, y: 200.0, layer: 0);
        Assert.True(combat.InCombat);
        Assert.False(combat.IsSteeringSampleValid(currentlyInCombat: false, preCombatEpoch));

        // Stale epoch cannot exit combat
        Assert.False(combat.TryExitCombat(preCombatEpoch, 102.0, 201.0, maxResumeDrift: 25.0, out _));

        // Valid combat epoch exits cleanly without relocate when drift is small
        Assert.True(combat.TryExitCombat(combat.CombatEpoch, 105.0, 204.0, maxResumeDrift: 25.0, out var needsRelocate));
        Assert.False(needsRelocate);
        Assert.False(combat.InCombat);
        Assert.False(guard.IsCurrent(combat.CombatEpoch));
    }
}
