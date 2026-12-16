using System;
using System.Collections.Generic;
using ApapNext.Core;
using ApapNext.Games.AzurPromilia;

namespace ApapNext.Plugins.Patrol;

public sealed class SproutValleyPatrolPlugin : IPluginTask
{
    private readonly IReadOnlyList<Waypoint> _route;
    private readonly ScreenGraph _graph;
    private readonly double _arrivalRadius;
    private readonly int _maxLaps;
    private readonly bool _enableSprint;
    private RouteTracker _tracker;
    private bool _takeoffDone;
    private double _lastProgressX;
    private double _lastProgressY;
    private long _lastProgressMs;
    private bool _hasProgressAnchor;

    public int CurrentWaypointIndex => _tracker.CurrentGoalIndex;
    public int CompletedLaps { get; private set; }
    public RouteValidationResult Validation { get; }
    public PluginMetadata Metadata { get; }

    public static IReadOnlyList<Waypoint> DefaultSproutValleyRoute { get; } = new[]
    {
        new Waypoint(-120.0, 40.0, "pass"),
        new Waypoint(-40.0, 95.0, "pass"),
        new Waypoint(45.0, 60.0, "pass"),
        new Waypoint(-20.0, -35.0, "pass")
    };

    public SproutValleyPatrolPlugin(
        IReadOnlyList<Waypoint>? route = null,
        double arrivalRadius = 12.0,
        int maxLaps = 0,
        UiTextCatalog? texts = null,
        bool enableSprint = false)
    {
        _route = route ?? DefaultSproutValleyRoute;
        _arrivalRadius = Math.Clamp(arrivalRadius, 0.5, 40.0);
        _maxLaps = Math.Max(0, maxLaps);
        _enableSprint = enableSprint;
        _graph = AzurScreens.BuildDefaultGraph();
        _tracker = new RouteTracker(_route);
        Validation = RouteValidator.Validate(_route, maxSegmentDistance: 2500.0);

        var ui = texts ?? UiTextCatalog.Shared;
        Metadata = new PluginMetadata(
            Id: "azur.patrol.sprout-valley",
            DisplayName: ui.Get("plugin.patrol.name"),
            GameId: "AzurPromilia",
            Version: "0.2.0",
            Description: ui.Get("plugin.patrol.desc"),
            ConfigSchema: new[]
            {
                new PluginConfigField("arrivalRadius", ui.Get("plugin.patrol.cfg.arrival_radius"), "number", "3.0"),
                new PluginConfigField("maxLaps", ui.Get("plugin.patrol.cfg.max_laps"), "number", "0"),
                new PluginConfigField("enableSprint", ui.Get("plugin.patrol.cfg.enable_sprint"), "boolean", "false")
            });
    }

    public void Reset()
    {
        _tracker = new RouteTracker(_route);
        CompletedLaps = 0;
        _takeoffDone = false;
        _hasProgressAnchor = false;
        _graph.ResetAllFailures();
    }

    public TaskStepResult EvaluateStep(PluginTickContext context, out PluginActionIntent intent)
    {
        if (!Validation.IsValid)
        {
            intent = new PluginActionIntent("InvalidRoute", Note: string.Join("; ", Validation.Errors));
            return new TaskStepResult(MadeProgress: false, StuckKey: "patrol_invalid_route");
        }

        if (_maxLaps > 0 && CompletedLaps >= _maxLaps)
        {
            intent = new PluginActionIntent("Complete", Note: UiTextCatalog.Shared.Get("status.patrol.laps_complete"));
            return new TaskStepResult(MadeProgress: true, Completed: true);
        }

        if (!string.Equals(context.CurrentScreen, AzurScreens.World, StringComparison.Ordinal))
        {
            var path = _graph.FindPath(context.CurrentScreen, AzurScreens.World);
            if (path is { Count: > 0 })
            {
                var step = path[0];
                intent = new PluginActionIntent("NavigateScreen", TargetScreen: step.ToScreen, TransitionId: step.Id);
                return new TaskStepResult(MadeProgress: false, StuckKey: $"patrol_return_world:{context.CurrentScreen}");
            }
            intent = new PluginActionIntent("WaitScreen", Note: UiTextCatalog.Shared.Get("status.patrol.unknown_screen"));
            return new TaskStepResult(MadeProgress: false);
        }

        if (!_takeoffDone)
        {
            _takeoffDone = true;
            intent = new PluginActionIntent("TakeoffAscend", Note: "takeoff+ascend 2.14s");
            return new TaskStepResult(MadeProgress: true);
        }

        var prevGoal = _tracker.CurrentGoalIndex;
        var proj = _tracker.Project(context.PlayerX, context.PlayerY, _arrivalRadius);
        if (proj.ReachedCurrentGoal)
        {
            _tracker.MarkActionCompleted(prevGoal);
            if (prevGoal == _route.Count - 1 && _tracker.CurrentGoalIndex == _route.Count - 1)
            {
                CompletedLaps++;
                if (_maxLaps > 0 && CompletedLaps >= _maxLaps)
                {
                    intent = new PluginActionIntent("Complete", Note: UiTextCatalog.Shared.Get("status.patrol.laps_complete"));
                    return new TaskStepResult(MadeProgress: true, Completed: true);
                }
                _tracker = new RouteTracker(_route);
            }
            intent = new PluginActionIntent("WaypointReached", Note: $"wp_{prevGoal}");
            return new TaskStepResult(MadeProgress: true);
        }

        var target = _route[_tracker.CurrentGoalIndex];
        var legStart = _tracker.CurrentGoalIndex > 0 ? _route[_tracker.CurrentGoalIndex - 1] : target;
        var steer = MinimapSteering.ComputeAlongLeg(
            context.PlayerX, context.PlayerY, context.PlayerHeadingRad,
            legStart.X, legStart.Y, target.X, target.Y, _arrivalRadius);
        if (steer.Arrived)
        {
            _tracker.MarkActionCompleted(_tracker.CurrentGoalIndex);
            intent = new PluginActionIntent("WaypointReached", Note: $"wp_{_tracker.CurrentGoalIndex}");
            return new TaskStepResult(MadeProgress: true);
        }

        var sprint = _enableSprint && steer.MoveForward && steer.Distance > 15.0 && Math.Abs(steer.TurnDeltaRad) < 0.25;
        intent = new PluginActionIntent("SteerMove", TurnDeltaRad: steer.TurnDeltaRad, MoveForward: steer.MoveForward, Note: $"wp_{_tracker.CurrentGoalIndex} dist={steer.Distance:F1}m", Sprint: sprint);

        var nowMs = Environment.TickCount64;
        if (!_hasProgressAnchor || _tracker.CurrentGoalIndex != prevGoal ||
            double.Hypot(context.PlayerX - _lastProgressX, context.PlayerY - _lastProgressY) >= 2.0)
        {
            _lastProgressX = context.PlayerX;
            _lastProgressY = context.PlayerY;
            _lastProgressMs = nowMs;
            _hasProgressAnchor = true;
            return new TaskStepResult(MadeProgress: true);
        }

        // Only escalate to recovery if position has genuinely stalled for 4+ seconds.
        if (nowMs - _lastProgressMs < 4000)
            return new TaskStepResult(MadeProgress: true);

        return new TaskStepResult(MadeProgress: false, StuckKey: $"patrol_wp_{_tracker.CurrentGoalIndex}");
    }
}
