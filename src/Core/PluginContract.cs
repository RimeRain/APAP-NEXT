using System;
using System.Collections.Generic;

namespace ApapNext.Core;

public sealed record PluginConfigField(
    string Key,
    string Label,
    string FieldType,
    string DefaultValue,
    IReadOnlyList<string>? Options = null);

public sealed record PluginMetadata(
    string Id,
    string DisplayName,
    string GameId,
    string Version,
    string Description,
    IReadOnlyList<PluginConfigField>? ConfigSchema = null);

public sealed record PluginTickContext(
    FramePacket? LatestFrame,
    string CurrentScreen,
    string? ObservedText = null,
    double PlayerX = 0.0,
    double PlayerY = 0.0,
    double PlayerHeadingRad = 0.0);

public sealed record PluginActionIntent(
    string Kind,
    string? TargetScreen = null,
    string? TransitionId = null,
    double? TurnDeltaRad = null,
    bool MoveForward = false,
    string? Note = null,
    bool Sprint = false,
    double VerticalDeltaSec = 0.0);

public interface IPluginTask
{
    PluginMetadata Metadata { get; }
    void Reset();
    TaskStepResult EvaluateStep(PluginTickContext context, out PluginActionIntent intent);
}
