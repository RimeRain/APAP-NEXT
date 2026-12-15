using System;
using System.Collections.Generic;
using ApapNext.Core;
using ApapNext.Games.AzurPromilia;

namespace ApapNext.Plugins.DailyClaim;

public sealed class DailyClaimPlugin : IPluginTask
{
    private readonly ScreenGraph _graph = AzurScreens.BuildDefaultGraph();
    private readonly OcrLexicon _ocrLexicon;
    private readonly string[] _targets;
    private int _targetIndex;

    public int ClaimedTargetsCount => _targetIndex;
    public PluginMetadata Metadata { get; }

    public DailyClaimPlugin(
        OcrLexicon? ocrLexicon = null,
        UiTextCatalog? texts = null,
        bool claimMail = true,
        bool claimDaily = true)
    {
        _ocrLexicon = ocrLexicon ?? AzurOcrCatalog.CreateDefaultLexicon();
        var targets = new List<string>(2);
        if (claimMail) targets.Add(AzurScreens.Mail);
        if (claimDaily) targets.Add(AzurScreens.DailyTasks);
        _targets = targets.ToArray();

        var ui = texts ?? UiTextCatalog.Shared;
        Metadata = new PluginMetadata(
            Id: "azur.daily.claim",
            DisplayName: ui.Get("plugin.daily.name"),
            GameId: "AzurPromilia",
            Version: "0.2.0",
            Description: ui.Get("plugin.daily.desc"),
            ConfigSchema: new[]
            {
                new PluginConfigField("claimMail", ui.Get("plugin.daily.cfg.claim_mail"), "boolean", "true"),
                new PluginConfigField("claimDaily", ui.Get("plugin.daily.cfg.claim_daily"), "boolean", "true")
            });
    }

    public void Reset()
    {
        _targetIndex = 0;
        _graph.ResetAllFailures();
    }

    public TaskStepResult EvaluateStep(PluginTickContext context, out PluginActionIntent intent)
    {
        if (_targetIndex >= _targets.Length)
        {
            if (string.Equals(context.CurrentScreen, AzurScreens.World, StringComparison.Ordinal))
            {
                intent = new PluginActionIntent("Complete", Note: UiTextCatalog.Shared.Get("status.daily.complete"));
                return new TaskStepResult(MadeProgress: true, Completed: true);
            }
            var returnPath = _graph.FindPath(context.CurrentScreen, AzurScreens.World);
            if (returnPath is { Count: > 0 })
            {
                var step = returnPath[0];
                intent = new PluginActionIntent("NavigateScreen", TargetScreen: step.ToScreen, TransitionId: step.Id);
                return new TaskStepResult(MadeProgress: true);
            }
            intent = new PluginActionIntent("SoftDismiss");
            return new TaskStepResult(MadeProgress: false, StuckKey: $"daily_return_world:{context.CurrentScreen}");
        }

        var goalScreen = _targets[_targetIndex];
        if (!string.Equals(context.CurrentScreen, goalScreen, StringComparison.Ordinal))
        {
            var path = _graph.FindPath(context.CurrentScreen, goalScreen);
            if (path is { Count: > 0 })
            {
                var step = path[0];
                intent = new PluginActionIntent("NavigateScreen", TargetScreen: step.ToScreen, TransitionId: step.Id);
                return new TaskStepResult(MadeProgress: false, StuckKey: $"daily_nav:{context.CurrentScreen}->{goalScreen}");
            }
            intent = new PluginActionIntent("SoftDismiss");
            return new TaskStepResult(MadeProgress: false, StuckKey: $"daily_unreachable:{goalScreen}");
        }

        var include = _ocrLexicon.GetTerms(AzurOcrCatalog.KeyClaimInclude);
        var exclude = _ocrLexicon.GetTerms(AzurOcrCatalog.KeyClaimExclude);
        if (ExclusiveTextMatcher.Matches(context.ObservedText, include, exclude))
        {
            intent = new PluginActionIntent("ClickClaim", TargetScreen: goalScreen, Note: context.ObservedText);
            return new TaskStepResult(MadeProgress: true);
        }

        _targetIndex++;
        intent = new PluginActionIntent("TargetDone", TargetScreen: goalScreen, Note: "Nothing left to claim");
        return new TaskStepResult(MadeProgress: true);
    }
}
