using APAPNext.Core.Screen;

namespace APAPNext.Tasks;

// One instance per destination/run. Only settled observations may resolve a pending edge.
public sealed class MenuNavigationTask(ScreenModel model, PageGraph graph, string destination,
    PagePermission allowed = PagePermission.None)
{
    public sealed record Evidence(IReadOnlySet<string> Hits, bool OverlayDetected = false,
        ScreenArea[]? CloseButtons = null, ScreenArea[]? SafeBlanks = null, TextRegion[]? Text = null);
    public enum Outcome { Wait, Act, Arrived, Blocked }
    public sealed record Decision(Outcome Outcome, PageEdge? Edge = null, EscapeStep? Dismiss = null);

    private readonly PageGraph.Navigation navigation = graph.NavigateTo(destination, allowed);
    private PageEdge? pending;
    private PopupEscapePolicy? escape;
    private string? lastOverlay;
    private int attempts;

    public Decision Next(Evidence evidence)
    {
        var actual = model.Recognize(evidence.Hits, evidence.OverlayDetected);
        if (actual.Transition) return new(Outcome.Wait);
        if (actual.UnknownOverlay)
        {
            escape ??= new(model.DangerWords);
            var step = escape.Next(evidence.CloseButtons ?? [], evidence.SafeBlanks ?? [], evidence.Text);
            return step == null ? new(Outcome.Blocked) : new(Outcome.Act, Dismiss: step);
        }
        if (actual.Overlay is { } overlay)
        {
            if (lastOverlay != overlay) attempts = 0;
            lastOverlay = overlay;
            if (++attempts > 3 || model.Pages[overlay].Interactions?.TryGetValue("close", out var area) != true || !area.Valid)
                return new(Outcome.Blocked);
            return new(Outcome.Act, Dismiss: new(EscapeAction.Close, area));
        }
        if (actual.BasePage == null) return new(Outcome.Wait);
        escape = null;
        lastOverlay = null;
        if (pending != null && pending.To != actual.BasePage) navigation.ReportFailure(pending.Id);
        pending = null;
        var path = navigation.Plan(actual);
        if (path == null) return new(Outcome.Blocked);
        if (path.Count == 0) return new(Outcome.Arrived);
        pending = path[0];
        return new(Outcome.Act, pending);
    }

    // Read awaits new settled evidence after each bounded action (including a failed transition).
    public async Task<Outcome> RunAsync(long runId, Func<CancellationToken, Task<Evidence>> read,
        Func<long, Decision, CancellationToken, Task> dispatch, Action releaseAll, CancellationToken token)
    {
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var evidence = await read(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var decision = Next(evidence);
                if (decision.Outcome is Outcome.Arrived or Outcome.Blocked) return decision.Outcome;
                if (decision.Outcome == Outcome.Act) await dispatch(runId, decision, token).ConfigureAwait(false);
            }
        }
        finally { releaseAll(); }
    }
}
