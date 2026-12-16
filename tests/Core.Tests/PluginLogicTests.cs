using ApapNext.Core;
using ApapNext.Games.AzurPromilia;
using ApapNext.Plugins.DailyClaim;
using ApapNext.Plugins.Patrol;
using Xunit;

namespace ApapNext.Core.Tests;

public sealed class PluginLogicTests
{
    [Fact]
    public void SproutValleyPatrol_RoutesBackToWorldAndAdvancesWaypoints()
    {
        var plugin = new SproutValleyPatrolPlugin();
        Assert.True(plugin.Validation.IsValid);

        // Off-world -> should navigate back toward World
        var offWorld = plugin.EvaluateStep(new PluginTickContext(null, AzurScreens.MainMenu), out var navIntent);
        Assert.Equal("NavigateScreen", navIntent.Kind);
        Assert.Equal(AzurScreens.World, navIntent.TargetScreen);
        Assert.False(offWorld.MadeProgress);

        // First World tick -> triggers TakeoffAscend
        var wp0 = SproutValleyPatrolPlugin.DefaultSproutValleyRoute[0];
        var takeoffRes = plugin.EvaluateStep(
            new PluginTickContext(null, AzurScreens.World, PlayerX: wp0.X, PlayerY: wp0.Y),
            out var takeoffIntent);
        Assert.True(takeoffRes.MadeProgress);
        Assert.Equal("TakeoffAscend", takeoffIntent.Kind);

        // After takeoff at start wp0 -> immediately steers toward wp1
        var steerRes = plugin.EvaluateStep(
            new PluginTickContext(null, AzurScreens.World, PlayerX: wp0.X, PlayerY: wp0.Y),
            out var steerIntent);
        Assert.True(steerRes.MadeProgress);
        Assert.Equal("SteerMove", steerIntent.Kind);
        Assert.Equal(1, plugin.CurrentWaypointIndex);

        // Arriving at wp1 -> emits WaypointReached and advances to wp2
        var wp1 = SproutValleyPatrolPlugin.DefaultSproutValleyRoute[1];
        var atWp1 = plugin.EvaluateStep(
            new PluginTickContext(null, AzurScreens.World, PlayerX: wp1.X, PlayerY: wp1.Y),
            out var reachIntent);
        Assert.True(atWp1.MadeProgress);
        Assert.Equal("WaypointReached", reachIntent.Kind);
        Assert.Equal(2, plugin.CurrentWaypointIndex);
    }

    [Fact]
    public void DailyClaim_RespectsExclusiveTextAndCompletesAllTargets()
    {
        var plugin = new DailyClaimPlugin();

        // From World -> routes toward Mail via MainMenu
        plugin.EvaluateStep(new PluginTickContext(null, AzurScreens.World), out var nav1);
        Assert.Equal("NavigateScreen", nav1.Kind);
        Assert.Equal(AzurScreens.MainMenu, nav1.TargetScreen);

        // On Mail with "一键领取" -> clicks claim
        var claimRes = plugin.EvaluateStep(new PluginTickContext(null, AzurScreens.Mail, ObservedText: "一键领取"), out var claimIntent);
        Assert.True(claimRes.MadeProgress);
        Assert.Equal("ClickClaim", claimIntent.Kind);

        // On Mail with "今日已领取" -> does NOT click, marks Mail done
        var doneMail = plugin.EvaluateStep(new PluginTickContext(null, AzurScreens.Mail, ObservedText: "今日已领取"), out var doneIntent);
        Assert.True(doneMail.MadeProgress);
        Assert.Equal("TargetDone", doneIntent.Kind);
        Assert.Equal(1, plugin.ClaimedTargetsCount);

        // On DailyTasks with "全部领取完毕" -> marks DailyTasks done
        plugin.EvaluateStep(new PluginTickContext(null, AzurScreens.DailyTasks, ObservedText: "全部领取完毕"), out _);
        Assert.Equal(2, plugin.ClaimedTargetsCount);

        // Back on World -> completes cleanly
        var finalRes = plugin.EvaluateStep(new PluginTickContext(null, AzurScreens.World), out var finalIntent);
        Assert.True(finalRes.Completed);
        Assert.Equal("Complete", finalIntent.Kind);
    }
}
