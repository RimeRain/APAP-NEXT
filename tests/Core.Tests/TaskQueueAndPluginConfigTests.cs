using System.Collections.Generic;
using ApapNext.Core;
using ApapNext.Games.AzurPromilia;
using ApapNext.Plugins.DailyClaim;
using ApapNext.Plugins.Patrol;
using Xunit;

namespace ApapNext.Core.Tests;

public sealed class TaskQueueAndPluginConfigTests
{
    [Fact]
    public void TaskQueue_SkipsDisabledItemsAndAdvancesSequentially()
    {
        var q = new TaskQueue(new[]
        {
            new TaskQueueItem("plugin.a", Enabled: false),
            new TaskQueueItem("plugin.b", Enabled: true),
            new TaskQueueItem("plugin.c", Enabled: false),
            new TaskQueueItem("plugin.d", Enabled: true)
        });

        Assert.Equal("plugin.b", q.CurrentPluginId);
        Assert.False(q.IsFinished);

        q.NotifyCompleted();
        Assert.Equal("plugin.d", q.CurrentPluginId);
        Assert.Equal(1, q.CompletedCount);

        q.NotifyCompleted();
        Assert.True(q.IsFinished);
        Assert.Null(q.CurrentPluginId);
        Assert.Equal(2, q.CompletedCount);
    }

    [Fact]
    public void TaskQueue_SkipsOnlyAfterConsecutiveCrashesAndResetsOnProgress()
    {
        var q = new TaskQueue(new[]
        {
            new TaskQueueItem("plugin.a", Enabled: true),
            new TaskQueueItem("plugin.b", Enabled: true)
        }, crashSkipThreshold: 3);

        Assert.False(q.NotifyCrash());
        Assert.False(q.NotifyCrash());
        Assert.Equal(2, q.ConsecutiveCrashes);
        Assert.Equal("plugin.a", q.CurrentPluginId);

        q.NotifyProgress();
        Assert.Equal(0, q.ConsecutiveCrashes);

        Assert.False(q.NotifyCrash());
        Assert.False(q.NotifyCrash());
        Assert.True(q.NotifyCrash());
        Assert.Equal(1, q.SkippedCount);
        Assert.Equal(0, q.ConsecutiveCrashes);
        Assert.Equal("plugin.b", q.CurrentPluginId);
    }

    [Fact]
    public void TaskQueue_EmptyOrAllDisabledStartsFinished()
    {
        var empty = new TaskQueue(System.Array.Empty<TaskQueueItem>());
        Assert.True(empty.IsFinished);
        Assert.Null(empty.CurrentPluginId);
        Assert.False(empty.NotifyCrash());

        var disabled = new TaskQueue(new[] { new TaskQueueItem("p1", Enabled: false) });
        Assert.True(disabled.IsFinished);
        Assert.Null(disabled.CurrentPluginId);
    }

    [Fact]
    public void PatrolPlugin_CompletesWhenMaxLapsReached()
    {
        var route = new List<Waypoint>
        {
            new(0, 0, "pass"),
            new(5, 0, "pass")
        };
        var plugin = new SproutValleyPatrolPlugin(route, arrivalRadius: 2.0, maxLaps: 1);

        var r1 = plugin.EvaluateStep(new PluginTickContext(null, AzurScreens.World, null, 0, 0, 0), out _);
        Assert.True(r1.MadeProgress);
        Assert.False(r1.Completed);

        var r2 = plugin.EvaluateStep(new PluginTickContext(null, AzurScreens.World, null, 5, 0, 0), out var intent2);
        Assert.True(r2.Completed);
        Assert.Equal("Complete", intent2.Kind);
        Assert.Equal(1, plugin.CompletedLaps);
    }

    [Fact]
    public void DailyClaimPlugin_RespectsTargetToggles()
    {
        var plugin = new DailyClaimPlugin(claimMail: false, claimDaily: true);
        var r1 = plugin.EvaluateStep(new PluginTickContext(null, AzurScreens.World), out var i1);
        Assert.Equal("NavigateScreen", i1.Kind);
        Assert.Equal(AzurScreens.DailyTasks, i1.TargetScreen);
        Assert.False(r1.Completed);

        var none = new DailyClaimPlugin(claimMail: false, claimDaily: false);
        var r2 = none.EvaluateStep(new PluginTickContext(null, AzurScreens.World), out var i2);
        Assert.True(r2.Completed);
        Assert.Equal("Complete", i2.Kind);
    }
}
