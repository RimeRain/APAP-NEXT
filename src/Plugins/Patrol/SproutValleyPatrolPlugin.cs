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

    public int CurrentWaypointIndex { get; private set; }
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
        new Waypoint(120.0, 200.0, "start"),
        new Waypoint(185.0, 230.0, "camp_east"),
        new Waypoint(240.0, 170.0, "hill_north"),
        new Waypoint(160.0, 140.0, "valley_return")
    };

    public SproutValleyPatrolPlugin(
        IReadOnlyList<Waypoint>? route = null,
        double arrivalRadius = 3.0)
    {
        _route = route ?? DefaultSproutValleyRoute;
        _arrivalRadius = arrivalRadius;
        _graph = AzurScreens.BuildDefaultGraph();
        Validation = RouteValidator.Validate(_route);
    }

    public void Reset()
    {
        CurrentWaypointIndex = 0;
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

        if (context.LatestFrame is not null)
        {
            var hud = CombatSignals.ReadSnapshot(context.LatestFrame);
            if (hud.LowHealth)
            {
                intent = new PluginActionIntent("EvadeOrHeal", Note: $"LowHP={hud.HpGreenRatio:F2}");
                return new TaskStepResult(MadeProgress: false, StuckKey: "patrol_low_hp");
            }
            if (hud.LikelyInCombat)
            {
                intent = new PluginActionIntent("EngageCombat", Note: $"Alert={hud.AlertRedRatio:F2}");
                return new TaskStepResult(MadeProgress: true);
            }
        }

        var target = _route[CurrentWaypointIndex];
        var steer = MinimapSteering.Compute(
            context.PlayerX, context.PlayerY, context.PlayerHeadingRad,
            target.X, target.Y, _arrivalRadius);

        if (steer.Arrived)
        {
            CurrentWaypointIndex++;
            if (CurrentWaypointIndex >= _route.Count)
            {
                CurrentWaypointIndex = 0;
                CompletedLaps++;
            }
            intent = new PluginActionIntent("WaypointReached", Note: target.ActionTag ?? $"wp_{CurrentWaypointIndex}");
            return new TaskStepResult(MadeProgress: true);
        }

        intent = new PluginActionIntent(
            "SteerMove",
            TurnDeltaRad: steer.TurnDeltaRad,
            MoveForward: steer.MoveForward,
            Note: $"dist={steer.Distance:F1}");
        return new TaskStepResult(MadeProgress: false);
    }
}
