namespace Apap.Core;

public sealed record PageEdge(string Id, string From, string To, double Cost, string? Binding = null,
    string? Hit = null, bool Reversible = true, string? Permission = null);
public sealed record PageSet(string Namespace, string[] Pages, PageEdge[] Edges);

/// <summary>Directed multigraph. Object visibility is known only for the first hop.</summary>
public sealed class PageGraph
{
    private readonly HashSet<string> _pages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<PageEdge>> _out = [];
    private readonly List<string> _rejected = [];
    public IReadOnlyList<string> Rejected => _rejected;

    public PageGraph(params PageSet[] sets)
    {
        var valid = new List<(PageSet Set, HashSet<string> Disabled)>();
        foreach (var set in sets)
        {
            HashSet<string> disabled = [];
            foreach (string page in set.Pages)
            {
                if (page.StartsWith(set.Namespace + ".", StringComparison.Ordinal) && _pages.Add(page)) continue;
                disabled.Add(page);
                _rejected.Add(page);
            }
            valid.Add((set, disabled));
        }

        HashSet<string> ids = [];
        foreach (var (set, disabled) in valid)
        foreach (var edge in set.Edges)
        {
            if (!_pages.Contains(edge.From) || !_pages.Contains(edge.To) ||
                disabled.Contains(edge.From) || disabled.Contains(edge.To) ||
                !edge.Id.StartsWith(set.Namespace + ".", StringComparison.Ordinal) ||
                (edge.Binding == null) == (edge.Hit == null) || !double.IsFinite(edge.Cost) ||
                edge.Cost <= 0 || !ids.Add(edge.Id))
            {
                _rejected.Add(edge.Id);
                continue;
            }
            if (!_out.TryGetValue(edge.From, out var list)) _out[edge.From] = list = [];
            list.Add(edge);
        }
    }

    public IEnumerable<string> Neighbors(string page) =>
        _out.TryGetValue(page, out var edges) ? edges.Select(edge => edge.To).Distinct() : [];

    public PageEdge[] Path(string from, string to, Func<PageEdge, bool> firstVisible,
        IReadOnlyDictionary<string, int>? failures = null, string? permission = null)
    {
        if (from == to || !_pages.Contains(to)) return [];
        Dictionary<string, double> best = new() { [from] = 0 };
        Dictionary<string, PageEdge> prior = [];
        var open = new PriorityQueue<string, double>();
        open.Enqueue(from, 0);
        while (open.TryDequeue(out string? page, out double cost))
        {
            if (cost > best[page]) continue;
            if (page == to)
            {
                List<PageEdge> hops = [];
                while (page != from)
                {
                    hops.Add(prior[page]);
                    page = prior[page].From;
                }
                hops.Reverse();
                return [.. hops];
            }
            if (!_out.TryGetValue(page, out var edges)) continue;
            foreach (var edge in edges)
            {
                if ((edge.Permission != null || !edge.Reversible) &&
                    (permission == null || permission != edge.Permission)) continue;
                if (page == from && !firstVisible(edge)) continue;
                int misses = failures?.GetValueOrDefault(edge.Id) ?? 0;
                if (misses >= 2) continue;
                double next = cost + edge.Cost + Math.Max(0, misses) * 30;
                if (best.TryGetValue(edge.To, out double known) && known <= next) continue;
                prior[edge.To] = edge;
                best[edge.To] = next;
                open.Enqueue(edge.To, next);
            }
        }
        return [];
    }
}
