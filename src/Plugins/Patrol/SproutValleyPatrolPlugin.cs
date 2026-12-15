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
    private RouteTracker _tracker;

    public int CurrentWaypointIndex => _tracker.CurrentGoalIndex;
    public int CompletedLaps { get; private set; }
    public RouteValidationResult Validation { get; }

    public PluginMetadata Metadata { get; } = new(
        Id: "azur.patrol.sprout-valley",
        DisplayName: UiTextCatalog.Shared.Get("plugin.patrol.name"),
        GameId: "AzurPromilia",
        Version: "0.1.0",
        Description: UiTextCatalog.Shared.Get("plugin.patrol.desc"));

    public static IReadOnlyList<Waypoint> DefaultSproutValleyRoute { get; } = new[]
    {
        new Waypoint(-120.0, 40.0, "pass"),
        new Waypoint(-40.0, 95.0, "pass"),
        new Waypoint(45.0, 60.0, "pass"),
        new Waypoint(-20.0, -35.0, "pass")
    };

    public SproutValleyPatrolPlugin(IReadOnlyList<Waypoint>? route = null, double arrivalRadius = 3.0)
    {
        _route = route ?? DefaultSproutValleyRoute;
        _arrivalRadius = arrivalRadius;
        _graph = AzurScreens.BuildDefaultGraph();
        _tracker = new RouteTracker(_route);
        Validation = RouteValidator.Validate(_route);
    }

    public void Reset()
    {
        _tracker = new RouteTracker(_route);
        CompletedLaps = 0;
        _graph.ResetAllFailures();
    }

    public TaskStepResult EvaluateStep(PluginTickContext context, out PluginActionIntent intent)
    {
        if (!Validation.IsValid)
        {
            intent = new PluginActionIntent("InvalidRoute", Note: string.Join("; ", Validation.Errors));
            return new TaskStepResult(MadeProgress: false, StuckKey: "patrol_invalid_route");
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
            intent = new PluginActionIntent("SoftDismiss", Note: UiTextCatalog.Shared.Get("status.patrol.unknown_screen"));
            return new TaskStepResult(MadeProgress: false, StuckKey: $"patrol_unknown_screen:{context.CurrentScreen}");
        }

        if (double.Hypot(_route[0].X - context.PlayerX, _route[0].Y - context.PlayerY) <= _arrivalRadius && _tracker.CurrentGoalIndex == 1 && CompletedLaps == 0)
        {
            intent = new PluginActionIntent("WaypointReached", Note: "wp_0");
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
                _tracker = new RouteTracker(_route);
            }
            intent = new PluginActionIntent("WaypointReached", Note: $"wp_{prevGoal}");
            return new TaskStepResult(MadeProgress: true);
        }

        var target = _route[_tracker.CurrentGoalIndex];
        var steer = MinimapSteering.Compute(context.PlayerX, context.PlayerY, context.PlayerHeadingRad, target.X, target.Y, _arrivalRadius);
        if (steer.Arrived)
        {
            _tracker.MarkActionCompleted(_tracker.CurrentGoalIndex);
            intent = new PluginActionIntent("WaypointReached", Note: $"wp_{_tracker.CurrentGoalIndex}");
            return new TaskStepResult(MadeProgress: true);
        }

        intent = new PluginActionIntent("SteerMove", TurnDeltaRad: steer.TurnDeltaRad, MoveForward: steer.MoveForward, Note: $"wp_{_tracker.CurrentGoalIndex} dist={steer.Distance:F1}m");
        return new TaskStepResult(MadeProgress: _tracker.CurrentGoalIndex != prevGoal || proj.CrossTrackError < 15.0, StuckKey: $"patrol_wp_{_tracker.CurrentGoalIndex}");
    }
}
