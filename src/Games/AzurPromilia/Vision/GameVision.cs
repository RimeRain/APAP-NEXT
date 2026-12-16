using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

public sealed class GameVision : IDisposable
{
    private readonly ScreenRules rules;
    private readonly ReadText readText;
    private readonly LineReader? model;
    private readonly PageGraph? graph;

    public GameVision(string visualRoot, string locale, ReadText readText, string? modelRoot = null,
        PageGraph? graph = null)
    {
        rules = ScreenRules.Load(visualRoot, locale);
        this.readText = readText;
        this.graph = graph;
        model = LineReader.Open(modelRoot, rules);
    }

    public async ValueTask<Scene> ObserveAsync(Frame frame, string? previousPage, string? targetPage,
        CancellationToken token, bool bossDetail = false)
    {
        token.ThrowIfCancellationRequested();
        using var analysis = new ScreenAnalysis(frame, rules, readText, model, graph);
        return await analysis.RecognizeAsync(previousPage, targetPage, token, bossDetail).ConfigureAwait(false);
    }

    public void Dispose()
    {
        model?.Dispose();
        rules.Dispose();
    }
}
