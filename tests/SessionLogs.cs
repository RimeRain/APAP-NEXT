using Apap.Core;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void SessionLogs()
    {
        var start = new DateTimeOffset(2026, 12, 19, 22, 0, 0, TimeSpan.FromHours(8));
        var boundary = new DateTimeOffset(2026, 12, 21, 20, 0, 0, TimeSpan.Zero);
        var current = LogRetention.NewSession(boundary);
        var ids = Enumerable.Range(0, 12).Select(i => LogRetention.NewSession(start.AddMinutes(i))).ToArray();
        var sessions = ids.Concat(ids).Select(id => (id, start.Date));
        var keep = LogRetention.Retained(sessions, boundary.AddSeconds(-1), current);
        Check(keep.Count == 12 && keep.Contains(current) && !keep.Contains(ids[0]) && keep.Contains(ids[1]),
            "last twelve launches including current, independent of number of archives");
        Check(LogRetention.Retained(sessions, boundary, current).SetEquals([current]),
            "expire at 04:00 Beijing on day three");
        var id = ids[0];
        var package = $"F11-{id}-20261220-010002-000-12.zip";
        Check(LogRetention.Identify("run-", $"run-{id}.log.3", boundary)?.Id == id &&
            LogRetention.Identify("F11-", package, boundary)?.Id == id &&
            LogRetention.Identify("F11-", package + $".{Guid.NewGuid():N}.tmp", boundary)?.Id == id &&
            LogRetention.Identify("events-", $"events-{id}.jsonl.2", boundary)?.Id == id,
            "parts, rotated traces, numbered archives and interrupted writes share the session");
        Check(LogRetention.Identify("F11-", package + ".backup.tmp", boundary) == null &&
            LogRetention.Identify("F11-", "manual.zip", boundary) == null &&
            LogRetention.Identify("run-", $"run-{id}.log.old", boundary) == null,
            "reject unrelated names");
        Check(LogRetention.Identify("run-", "run-20261219.log", start.AddHours(3))?.Day == start.Date.AddDays(1),
            "legacy retention accounts for Beijing date of last write");
    }
}
