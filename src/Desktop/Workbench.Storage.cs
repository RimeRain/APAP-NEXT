using Apap.Games.AzurPromilia;
using Apap.Plugins.JapaneseClient;
using Apap.Plugins.Patrol;

namespace Apap.Desktop;

internal sealed partial class Workbench
{
    private sealed record CleanupPlan(Guid Id, DateTimeOffset Cutoff, RunJournal.HistorySize? History,
        HashSet<KiboResources.ReviewFile>? Images);
    private CleanupPlan? _cleanup;

    // Both clients share this data root. A size estimate never authorizes deletion.
    internal static object StorageUsage(string root, CancellationToken cancel)
    {
        var groups = new Dictionary<string, (long Count, long Bytes)>();
        bool partial = false;
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.TryPop(out var folder))
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) { partial = true; continue; }
                foreach (var item in folder.EnumerateFileSystemInfos())
                {
                    cancel.ThrowIfCancellationRequested();
                    if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) { partial = true; continue; }
                    if (item is DirectoryInfo child)
                    {
                        pending.Push(child);
                        continue;
                    }
                    var file = (FileInfo)item;
                    string path = Path.GetRelativePath(root, file.FullName).Replace(Path.DirectorySeparatorChar, '/').ToLowerInvariant();
                    string category = Category(path, file.Extension.ToLowerInvariant());
                    var total = groups.GetValueOrDefault(category);
                    groups[category] = (total.Count + 1, total.Bytes + file.Length);
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { partial = true; }
        }
        return new { partial, groups = groups.ToDictionary(pair => pair.Key, pair => new { pair.Value.Count, pair.Value.Bytes }) };

        static string Category(string path, string extension)
        {
            if (path.StartsWith("webview2/") || path.StartsWith("cache/")) return "cache";
            if (path.StartsWith("records/exports/")) return "exports";
            if (path.StartsWith("records/logs/") || path.StartsWith("diagnostics/events-") || extension == ".log") return "logs";
            if (path is "records/runs.sqlite3" or "records/runs.sqlite3-wal" or "records/runs.sqlite3-shm"
                or "records/runs.sqlite3-journal") return "database";
            if (path.StartsWith("maps/") && extension == ".png") return "maps";
            if (path.StartsWith("minimap-review/") && extension is ".jpg" or ".png") return "review";
            if (extension is ".jpg" or ".png" && (path.StartsWith("screenshots/") || path.StartsWith("found/") ||
                path.StartsWith("diagnostics/") || path.StartsWith("daily-chests/captures/"))) return "shots";
            return "other";
        }
    }

    // Invoked under _changes. Only the last preview can be consumed, exactly once.
    private async Task<object> ManageStorage(string command, JsonElement body, CancellationToken cancel)
    {
        var plan = _cleanup;
        _cleanup = null;
        if (command == "previewStorage")
        {
            int days = body.GetProperty("days").GetInt32();
            string scope = ReadString(body, "scope");
            bool allImages = scope == "images" && days == 0;
            if (scope is not ("history" or "images") || !allImages && days is not (1 or 3 or 7 or 15 or 30))
                throw new DataError("error.json");
            var cutoff = DateTimeOffset.UtcNow.AddDays(-days).ToLocalTime();
            var history = scope == "history" ? await _journal.HistoryAsync(Patrol.Spec.Id, KiboResources.ScanKinds,
                cutoff, JapaneseClient.Locale, cancel).ConfigureAwait(false) : null;
            var images = scope == "images" ? KiboResources.ReviewFiles(_root, cutoff, cancel) : null;
            _cleanup = new(Guid.NewGuid(), cutoff, history, images);
            return new
            {
                _cleanup.Id, cutoff, count = images?.Count ?? 0, bytes = images?.Sum(item => item.Bytes) ?? 0,
                history = history == null ? null : new
                {
                    history.Batches, history.Runs, history.DefaultRuns, japaneseRuns = history.ProfileRuns,
                    history.Samples, history.Discoveries, history.Reviewed
                }
            };
        }
        if (command != "cleanStorage" || plan == null || plan.Id != body.GetProperty("id").GetGuid())
            throw new DataError("storage.stale");
        if (plan.History != null)
        {
            await _journal.HistoryAsync(Patrol.Spec.Id, KiboResources.ScanKinds, plan.Cutoff,
                JapaneseClient.Locale, cancel, plan.History).ConfigureAwait(false);
            return new { count = 0, bytes = 0L, skipped = 0 };
        }
        var files = plan.Images!;
        var removed = _kiboResources.RemoveReviews(_root, plan.Cutoff, files, cancel);
        int skipped = files.Count - removed.Count;
        _log.Add(skipped == 0 ? "storage.picturesRemoved" : "storage.picturesSkipped", $"{removed.Count}/{files.Count}");
        return new { removed.Count, removed.Bytes, skipped };
    }
}
