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

        // At first waypoint -> advances index with verified progress
        var wp0 = SproutValleyPatrolPlugin.DefaultSproutValleyRoute[0];
        var atWp = plugin.EvaluateStep(
            new PluginTickContext(null, AzurScreens.World, PlayerX: wp0.X, PlayerY: wp0.Y),
            out var reachIntent);
        Assert.True(atWp.MadeProgress);
        Assert.Equal("WaypointReached", reachIntent.Kind);
        Assert.Equal(1, plugin.CurrentWaypointIndex);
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
