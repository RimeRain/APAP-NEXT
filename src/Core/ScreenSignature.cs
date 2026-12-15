namespace Apap.Core;

public sealed record ScreenSignature(string Id, string[]? All = null, string[]? Any = null, string[]? Exclude = null)
{
    public bool Matches(IReadOnlyDictionary<string, PixelRect> hits) =>
        (All is null || All.All(hits.ContainsKey)) && (Any is null || Any.Any(hits.ContainsKey))
        && (Exclude is null || !Exclude.Any(hits.ContainsKey));

    public static string? Select(ScreenSignature[] pages, IReadOnlyDictionary<string, PixelRect> hits,
        PageGraph? graph, string? previous, string? target)
    {
        string? Match(string? id)
        {
            if (id is null) return null;
            var rule = Array.Find(pages, item => item.Id == id);
            return rule?.Matches(hits) == true ? id : null;
        }

        if (Match(previous) is { } same) return same;
        if (previous is not null && graph is not null)
            foreach (var neighbor in graph.Neighbors(previous))
                if (Match(neighbor) is { } next) return next;
        return Match(target) ?? pages.FirstOrDefault(rule => rule.Matches(hits))?.Id;
    }
}
