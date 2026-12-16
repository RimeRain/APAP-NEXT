namespace APAPNext.Core.Screen;

[Flags]
public enum PagePermission { None = 0, Spend = 1, Purchase = 2, Exit = 4 }

public enum PageAction { Shortcut, Click, Escape }

public sealed record PageEdge(string Id, string From, string To, int Cost, PageAction Action,
    string? Target = null, PagePermission Requires = PagePermission.None);

public sealed class PageGraph
{
    private readonly ILookup<string, PageEdge> outgoing;
    private readonly Dictionary<string, PageEdge> byId;
    private readonly long penalty;

    public PageGraph(IEnumerable<PageEdge> edges)
    {
        byId = edges.ToDictionary(e => e.Id);
        foreach (var edge in byId.Values)
        {
            if (edge.Cost <= 0 || string.IsNullOrWhiteSpace(edge.Id) || string.IsNullOrWhiteSpace(edge.From)
                || string.IsNullOrWhiteSpace(edge.To) || !Enum.IsDefined(edge.Action)
                || edge.Action != PageAction.Escape && string.IsNullOrWhiteSpace(edge.Target))
                throw new ArgumentException("Invalid page edge", nameof(edges));
        }
        outgoing = byId.Values.ToLookup(e => e.From);
        // One failure makes any clean simple path preferable, without removing the last route.
        penalty = byId.Values.Sum(e => (long)e.Cost);
    }

    public Navigation NavigateTo(string destination, PagePermission allowed = PagePermission.None) =>
        new(this, destination, allowed);

    public sealed class Navigation
    {
        private readonly PageGraph graph;
        private readonly string destination;
        private readonly PagePermission allowed;
        private readonly Dictionary<string, long> extraCost = [];

        internal Navigation(PageGraph graph, string destination, PagePermission allowed)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(destination);
            this.graph = graph;
            this.destination = destination;
            this.allowed = allowed;
        }

        public void ReportFailure(string edgeId)
        {
            if (!graph.byId.ContainsKey(edgeId)) throw new ArgumentException("Unknown edge", nameof(edgeId));
            extraCost[edgeId] = checked(extraCost.GetValueOrDefault(edgeId) + graph.penalty);
        }

        // Execute only the first step, then plan from fresh evidence. Empty = arrived; null = blocked.
        public IReadOnlyList<PageEdge>? Plan(ScreenState actual)
        {
            if (actual.Top != ScreenLayer.BasePage || actual.BasePage is not { } start) return null;
            var distances = new Dictionary<string, long> { [start] = 0 };
            var previous = new Dictionary<string, PageEdge>();
            var queue = new PriorityQueue<string, long>();
            queue.Enqueue(start, 0);
            while (queue.TryDequeue(out var page, out var distance))
            {
                if (distance != distances[page]) continue;
                if (page == destination)
                {
                    var path = new List<PageEdge>();
                    while (previous.TryGetValue(page, out var step))
                    {
                        path.Add(step);
                        page = step.From;
                    }
                    path.Reverse();
                    return path;
                }
                foreach (var edge in graph.outgoing[page])
                {
                    if ((edge.Requires & allowed) != edge.Requires) continue;
                    var candidate = checked(distance + edge.Cost + extraCost.GetValueOrDefault(edge.Id));
                    if (candidate >= distances.GetValueOrDefault(edge.To, long.MaxValue)) continue;
                    distances[edge.To] = candidate;
                    previous[edge.To] = edge;
                    queue.Enqueue(edge.To, candidate);
                }
            }
            return null;
        }
    }
}
