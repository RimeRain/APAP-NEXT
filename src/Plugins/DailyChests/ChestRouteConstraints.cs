namespace Apap.Plugins.DailyChests;

public sealed partial class ChestRoutePlanner
{
    private static (List<ResolvedChestNode> Free, List<ResolvedChestNode> Deferred) SeparateDeferredFollowers(
        List<ResolvedChestNode> chests)
    {
        var byId = chests.ToDictionary(c => c.Entry.Id, StringComparer.Ordinal);
        List<ResolvedChestNode> free = [];
        List<ResolvedChestNode> deferred = [];
        foreach (var node in chests)
        {
            if (HasValidInBucketPredecessor(node, byId))
                deferred.Add(node);
            else
                free.Add(node);
        }
        if (free.Count == 0)
            return ([.. chests], []);
        return (free, deferred);
    }

    private static bool HasValidInBucketPredecessor(
        ResolvedChestNode node,
        Dictionary<string, ResolvedChestNode> byId)
    {
        if (node.AfterChestId == null || !byId.ContainsKey(node.AfterChestId)) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal) { node.Entry.Id };
        string? cur = node.AfterChestId;
        while (cur != null && byId.TryGetValue(cur, out var pred))
        {
            if (!seen.Add(pred.Entry.Id)) return false;
            cur = pred.AfterChestId;
        }
        return true;
    }

    private static List<ResolvedChestNode> InsertDeferredFollowers(
        List<ResolvedChestNode> ordered,
        List<ResolvedChestNode> deferred)
    {
        if (deferred.Count == 0) return ordered;
        var result = new List<ResolvedChestNode>(ordered);
        var pending = new List<ResolvedChestNode>(deferred);
        bool progressed = true;
        while (pending.Count > 0 && progressed)
        {
            progressed = false;
            for (int i = 0; i < pending.Count; i++)
            {
                var node = pending[i];
                int predIdx = result.FindIndex(c => string.Equals(c.Entry.Id, node.AfterChestId, StringComparison.Ordinal));
                if (predIdx < 0) continue;
                // Keep SegmentEndTeleport chests at the tail; otherwise insert immediately after predecessor.
                int insertIdx = result[predIdx].IsTerminal ? predIdx : predIdx + 1;
                result.Insert(insertIdx, node);
                pending.RemoveAt(i);
                progressed = true;
                break;
            }
        }
        if (pending.Count > 0) result.AddRange(pending);
        return result;
    }

    private static bool IsOrderBoundPair(ResolvedChestNode prev, ResolvedChestNode next) =>
        string.Equals(next.AfterChestId, prev.Entry.Id, StringComparison.Ordinal) ||
        (next.IsTerminal && string.Equals(prev.AfterChestId, next.Entry.Id, StringComparison.Ordinal));

    private static List<ResolvedTeleport> FilterTeleportsForNode(
        ResolvedChestNode node,
        List<ResolvedTeleport> teleports)
    {
        if (node.PreferredTeleport != null)
        {
            var preferred = teleports.Where(tp => string.Equals(tp.Name, node.PreferredTeleport, StringComparison.OrdinalIgnoreCase)).ToList();
            if (preferred.Count > 0) return preferred;
        }
        var allowed = teleports.Where(tp => node.AllowsTeleport(tp.Name)).ToList();
        return allowed.Count > 0 ? allowed : teleports;
    }

    private static List<SegmentBucket> ExtractSoloSegments(
        List<ResolvedChestNode> unvisited,
        Dictionary<string, (ResolvedTeleport Teleport, double TimeSeconds)> bestTpMap)
    {
        List<SegmentBucket> solos = [];
        for (int i = unvisited.Count - 1; i >= 0; i--)
        {
            if (!unvisited[i].SoloSegment) continue;
            var node = unvisited[i];
            unvisited.RemoveAt(i);
            var bucket = new SegmentBucket(bestTpMap[node.Entry.Id].Teleport);
            bucket.Chests.Add(node);
            solos.Add(bucket);
        }
        solos.Reverse();
        return solos;
    }
}
