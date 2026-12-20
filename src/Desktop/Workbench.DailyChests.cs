using Apap.Games.AzurPromilia;
using Apap.Plugins.DailyChests;

namespace Apap.Desktop;

internal sealed partial class Workbench
{
    private sealed record ChestDisplay(string Map, string Id, string Title);
    private volatile ChestDisplay? _chestDisplay;

    private string ChestTitle(DailyChestsFactory.Plan plan, PlannedChestSegment segment, int index)
    {
        string label = plan.Labels.GetValueOrDefault(segment.Route.Points[0].Position, segment.SegmentId);
        string title = $"{index + 1:D2} {label.Split('·')[0].Trim()}";
        return segment.TouchdownResetsByWaypointIndex == null ? title : title + " · " + _text("dailyChests.cave");
    }

    private Dictionary<string, string> ChestRuns(string mapId, DateOnly cycle)
    {
        var latest = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int page = 1; ; page++)
        {
            var history = _journal.History(page, 100, DailyChestsActivity.Spec.Id);
            foreach (var row in history.Items)
            {
                if (_chestLedger.ResolveCycleDate(row.Time) < cycle) return latest;
                if ((row.MapId == mapId || row.MapId.Length == 0) && row.RouteId.Length > 0 &&
                    _chestLedger.ResolveCycleDate(row.Time) == cycle)
                    latest.TryAdd(row.RouteId, row.Status);
            }
            if (page * 100 >= history.Total) return latest;
        }
    }

    private object DailyChestsPlan(JsonElement body)
    {
        string? requested = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("mapId", out var id)
            ? id.GetString() : null;
        string mapId = string.IsNullOrWhiteSpace(requested) ? _library.Atlas.Id : requested;
        var cycleDate = _chestLedger.ResolveCycleDate(DateTimeOffset.UtcNow);
        object Empty() => new { mapId, configured = false, cycleDate, segments = Array.Empty<object>() };
        if (!GameLibrary.Supported(mapId)) return Empty();
        DailyChestsFactory.Plan plan;
        try
        {
            var target = _library.AssetsFor(mapId);
            if (target.MapPath == null || target.NavMesh == null && !DailyChestsFactory.HasBakedStaticNav(target.Atlas.Id, _content, _root)) return Empty();
            plan = DailyChestsFactory.ReadPlan(target.Atlas, target.NavMesh, _content, _root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DataError or JsonException or KeyNotFoundException)
        {
            return Empty();
        }

        var runs = ChestRuns(mapId, cycleDate);
        lock (_chestLedger)
        {
            if (_savedChestLedgerCycle != cycleDate) LoadChestLedger(cycleDate);
            var segments = plan.Segments.Select((segment, index) =>
            {
                var points = segment.Route.Points.Select(p => p.Position).ToArray();
                var chests = segment.CheckpointsByWaypointIndex
                    .OrderBy(kv => kv.Key)
                    .Select(kv => new
                    {
                        x = kv.Value.ChestPosition.X,
                        y = kv.Value.ChestPosition.Y,
                        done = _chestLedger.IsCompletedForCycle(kv.Value.ChestId, cycleDate)
                    }).ToArray();
                double distanceMeters = 0;
                for (int i = 1; i < points.Length; i++) distanceMeters += points[i - 1].DistanceTo(points[i]);
                return new
                {
                    id = segment.SegmentId, title = ChestTitle(plan, segment, index), mapId,
                    chestCount = segment.CheckpointsByWaypointIndex.Count, waypointCount = points.Length,
                    distanceMeters, isCave = segment.TouchdownResetsByWaypointIndex != null,
                    status = _chestLedger.SegmentStatus(cycleDate, segment, runs.GetValueOrDefault(segment.SegmentId)),
                    points, chests
                };
            }).ToArray();
            return new { mapId, configured = true, cycleDate, segments };
        }
    }

    private DailyChestsFactory.Plan PrepareChests(Job job, GameAssets target, DateOnly cycle)
    {
        _chestDisplay = null;
        lock (_chestLedger)
        {
            // Loading merges disk with live entries. Keep the last persisted baseline for the next snapshot.
            string? persisted = _savedChestLedgerCycle == cycle ? _savedChestLedgerJson : null;
            LoadChestLedger(cycle);
            if (persisted != null) _savedChestLedgerJson = persisted;
            if (_savedChestLedgerCycle != cycle && File.Exists(ChestLedgerFile(cycle)))
                throw new DataError("dailyChests.corruptLedger");
        }
        if (target.NavMesh == null && !DailyChestsFactory.HasBakedStaticNav(target.Atlas.Id, _content, _root) && !string.IsNullOrWhiteSpace(job.RouteId)) throw new DataError("atlas.required");
        var plan = DailyChestsFactory.ReadPlan(target.Atlas, target.NavMesh, _content, _root);
        var selected = string.IsNullOrWhiteSpace(job.RouteId) ? null : DailyChestSelection.Find(plan.Segments, job.RouteId);
        if (!job.Resume)
        {
            lock (_chestLedger)
            {
                if (selected == null) _chestLedger.ClearCycle(cycle);
                else _chestLedger.ClearChests(cycle, DailyChestSelection.ChestIds(selected));
                SaveChestLedger();
            }
        }
        string title = selected == null ? _text("task.dailyChests") :
            ChestTitle(plan, selected, plan.Segments.TakeWhile(s => s != selected).Count());
        _chestDisplay = new(target.Atlas.Id, job.RouteId, title);
        return plan;
    }
}
