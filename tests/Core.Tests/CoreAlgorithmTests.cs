using System.Linq;
using ApapNext.Core;
using Xunit;

namespace ApapNext.Core.Tests;

public sealed class CoreAlgorithmTests
{
    [Fact]
    public void FrameSlot_Publish_OverwritesPreviousFrameWithoutQueueing()
    {
        var slot = new FrameSlot();
        var f1 = slot.Publish(1920, 1080, new byte[] { 1, 2, 3, 4 }, 100);
        var f2 = slot.Publish(1920, 1080, new byte[] { 5, 6, 7, 8 }, 200);

        Assert.Equal(1, f1.Sequence);
        Assert.Equal(2, f2.Sequence);
        Assert.Same(f2, slot.Latest);
        Assert.Equal(2, slot.Sequence);
    }

    [Fact]
    public void ScreenGraph_Dijkstra_DetoursAroundFailingEdge()
    {
        var graph = new ScreenGraph();
        graph.AddTransition(new ScreenTransition("direct", "World", "Mail", Cost: 1.0));
        graph.AddTransition(new ScreenTransition("via_menu", "World", "Menu", Cost: 1.0));
        graph.AddTransition(new ScreenTransition("menu_mail", "Menu", "Mail", Cost: 1.5));

        var initial = graph.FindPath("World", "Mail");
        Assert.NotNull(initial);
        Assert.Single(initial!);
        Assert.Equal("direct", initial![0].Id);

        graph.RecordFailure("direct");
        var detour = graph.FindPath("World", "Mail");
        Assert.NotNull(detour);
        Assert.Equal(2, detour!.Count);
        Assert.Equal("via_menu", detour[0].Id);
        Assert.Equal("menu_mail", detour[1].Id);
    }

    [Fact]
    public void ScreenGraph_BlocksResourceConsumingTransitionByDefault()
    {
        var graph = new ScreenGraph();
        graph.AddTransition(new ScreenTransition("spend", "Shop", "Done", Cost: 1.0, Reversible: false, ConsumesResource: true));

        Assert.Null(graph.FindPath("Shop", "Done", allowResourceConsumption: false));
        var allowed = graph.FindPath("Shop", "Done", allowResourceConsumption: true);
        Assert.NotNull(allowed);
        Assert.Single(allowed!);
    }

    [Fact]
    public void RecoveryLadder_EscalatesPerStuckPointAndResetsOnProgress()
    {
        var ladder = new RecoveryLadder();
        Assert.Equal(RecoveryLevel.SoftDismiss, ladder.Escalate("stuck_a"));
        Assert.Equal(RecoveryLevel.SoftDismiss, ladder.Escalate("stuck_a"));
        Assert.Equal(RecoveryLevel.Reorient, ladder.Escalate("stuck_a"));
        Assert.Equal(RecoveryLevel.Reorient, ladder.Escalate("stuck_a"));
        Assert.Equal(RecoveryLevel.Relocate, ladder.Escalate("stuck_a"));
        Assert.Equal(RecoveryLevel.Relocate, ladder.Escalate("stuck_a"));
        Assert.Equal(RecoveryLevel.ProcessRestart, ladder.Escalate("stuck_a"));
        Assert.Equal(RecoveryLevel.ProcessRestart, ladder.Escalate("stuck_a"));

        Assert.Equal(RecoveryLevel.SoftDismiss, ladder.Escalate("stuck_b"));
        Assert.Equal(1, ladder.ConsecutiveFailures);

        ladder.NotifyProgress();
        Assert.Null(ladder.CurrentStuckKey);
        Assert.Equal(0, ladder.ConsecutiveFailures);
    }

    [Fact]
    public void ExclusiveTextMatcher_RejectsExcludedPhraseBeforePositiveMatch()
    {
        var include = new[] { "领取" };
        var exclude = new[] { "已领取", "不可领取" };

        Assert.True(ExclusiveTextMatcher.Matches("一键领取", include, exclude));
        Assert.False(ExclusiveTextMatcher.Matches("今日已领取", include, exclude));
        Assert.False(ExclusiveTextMatcher.Matches("暂不可领取", include, exclude));
    }

    [Fact]
    public void CoordinateMap_ProjectsAndClampsNormalizedCoordinates()
    {
        var client = CoordinateMap.NormalizedToClient(0.5, 0.5, 1920, 1080);
        Assert.Equal(new PixelPoint(960, 540), client);

        var clamped = CoordinateMap.NormalizedToClient(1.5, -0.2, 1920, 1080);
        Assert.Equal(new PixelPoint(1919, 0), clamped);

        var screen = CoordinateMap.NormalizedToScreen(0.0, 1.0, new PixelRect(100, 50, 1280, 720));
        Assert.Equal(new PixelPoint(100, 769), screen);

        var roi = CoordinateMap.NormalizedRoiToClient(0.25, 0.5, 0.5, 0.25, 1000, 800);
        Assert.Equal(new PixelRect(250, 400, 500, 200), roi);
    }

    [Fact]
    public void FrameMetrics_ComputesDiffColorRatioAndStability()
    {
        var redBuf = new byte[4 * 4 * 4];
        for (var i = 0; i < redBuf.Length; i += 4)
        {
            redBuf[i] = 0; redBuf[i + 1] = 0; redBuf[i + 2] = 255; redBuf[i + 3] = 255;
        }
        var blueBuf = new byte[4 * 4 * 4];
        for (var i = 0; i < blueBuf.Length; i += 4)
        {
            blueBuf[i] = 255; blueBuf[i + 1] = 0; blueBuf[i + 2] = 0; blueBuf[i + 3] = 255;
        }

        var f1 = new FramePacket(1, 10, 4, 4, redBuf);
        var f2 = new FramePacket(2, 20, 4, 4, redBuf);
        var f3 = new FramePacket(3, 30, 4, 4, blueBuf);

        Assert.Equal(0.0, FrameMetrics.ComputeMeanAbsDiff(f1, f2, strideStep: 1), 6);
        Assert.True(FrameMetrics.ComputeMeanAbsDiff(f1, f3, strideStep: 1) > 0.6);

        var redRatio = FrameMetrics.ComputeColorRatio(f1, new PixelRect(0, 0, 4, 4), (b, g, r) => r > 200 && b < 20, strideStep: 1);
        Assert.Equal(1.0, redRatio, 6);

        var gate = new FrameStabilityGate(stableThreshold: 0.01, requiredStableFrames: 2, freezeFrameLimit: 4);
        gate.Observe(f1);
        gate.Observe(f2);
        Assert.False(gate.IsStable);
        gate.Observe(f2);
        Assert.True(gate.IsStable);
        gate.Observe(f3);
        Assert.False(gate.IsStable);
    }

    [Fact]
    public void RingBlackbox_DefaultOff_AndOverwritesOldestWhenEnabled()
    {
        var box = new RingBlackbox(capacity: 16);
        Assert.False(box.Enabled);
        box.Record("Test", "ignored");
        Assert.Empty(box.Snapshot());

        box.Enabled = true;
        for (var i = 0; i < 20; i++)
            box.Record("Step", $"m{i}");

        var snap = box.Snapshot();
        Assert.Equal(16, snap.Count);
        Assert.Equal("m4", snap.First().Message);
        Assert.Equal("m19", snap.Last().Message);
    }

    [Fact]
    public void RouteValidator_DetectsInvalidCoordsAndComputesLength()
    {
        var ok = RouteValidator.Validate(new[]
        {
            new Waypoint(0, 0),
            new Waypoint(3, 4),
            new Waypoint(3, 14)
        });
        Assert.True(ok.IsValid);
        Assert.Equal(15.0, ok.TotalLength, 6);

        var bad = RouteValidator.Validate(new[]
        {
            new Waypoint(0, 0),
            new Waypoint(500, 0),
            new Waypoint(double.NaN, 1)
        }, maxSegmentDistance: 200.0);
        Assert.False(bad.IsValid);
        Assert.Equal(2, bad.Errors.Count);
    }

    [Fact]
    public void CoordinateMap_TryIntersectRect_HandlesMultiMonitorOffsets()
    {
        // Secondary monitor at (-1920, 0, 1920, 1080), client window at (-1600, 100, 1280, 720)
        var monitor = new PixelRect(-1920, 0, 1920, 1080);
        var client = new PixelRect(-1600, 100, 1280, 720);
        Assert.True(CoordinateMap.TryIntersectRect(client, monitor, out var hit));
        Assert.Equal(client, hit);

        var disjoint = new PixelRect(100, 100, 800, 600);
        Assert.False(CoordinateMap.TryIntersectRect(disjoint, monitor, out _));
    }
}
