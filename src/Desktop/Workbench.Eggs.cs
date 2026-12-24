using System.Text.Json;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;
using Apap.Plugins.EggThief;
using Apap.Plugins.JapaneseClient;

namespace Apap.Desktop;

internal sealed partial class Workbench
{
    private volatile WeakReference<EggActivity>? _eggs;
    private EggActivity? CurrentEggs => _eggs != null && _eggs.TryGetTarget(out var active) ? active : null;
    private readonly Lock _eggLock = new();
    private readonly Dictionary<string, EggResult[]> _eggHistory = [];
    private Task _eggWriter = Task.CompletedTask;
    private string EggFile => ProfileFile(_root, IsJapanese, Path.Combine("eggs", "results.json"));

    private EggResult[] HistoryFor(string file)
    {
        lock (_eggLock)
        {
            if (_eggHistory.TryGetValue(file, out var rows)) return rows;
            try
            {
                return _eggHistory[file] = File.Exists(file) ? JsonFile.Read<EggResult[]>(file) : [];
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or DataError)
            {
                throw new DataError("egg.historyError", e);
            }
        }
    }

    private void RecordEgg(string file, EggResult result, byte[]? image)
    {
        // Update the daily filter immediately, then write ordered snapshots off the input loop.
        lock (_eggLock)
        {
            string? name = image == null ? null : Guid.NewGuid().ToString("N") + ".jpg";
            var old = _eggHistory[file];
            EggResult[] rows = [result with { Evidence = name }, .. old.Take(999)];
            SaveEggs(file, rows, name, image, old.Skip(999));
        }
    }

    // Called under _eggLock so historical OCR updates and live receipts cannot overwrite one another.
    private void SaveEggs(string file, EggResult[] rows, string? name, byte[]? image, IEnumerable<EggResult> expired)
    {
        _eggHistory[file] = rows;
        var prior = _eggWriter;
        _eggWriter = Task.Run(async () =>
        {
            await prior.ConfigureAwait(false);
            try
            {
                string folder = Path.GetDirectoryName(file)!;
                JsonFile.Save(file, rows);
                if (name != null && image != null)
                    await File.WriteAllBytesAsync(Path.Combine(folder, name), image).ConfigureAwait(false);
                foreach (var item in expired)
                    if (ValidEvidence(item.Evidence)) File.Delete(Path.Combine(folder, item.Evidence!));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                _log.Add("egg.historyError", e.GetType().Name, failure: true);
            }
        });
    }

    private async Task<Dictionary<string, EggPhoto>> EggGallery(JsonElement body, CancellationToken cancel)
    {
        var names = body.GetProperty("names").Deserialize<string[]>();
        if (names is not { Length: > 0 and <= 16 } || names.Any(n => !ValidEvidence(n)))
            throw new DataError("error.job");
        var file = EggFile;
        var rows = HistoryFor(file);
        Task pending;
        lock (_eggLock) pending = _eggWriter;
        await pending.WaitAsync(cancel).ConfigureAwait(false);
        using var photos = new EggPhotos(BundledGameContent, _settings.GameLocale, _library.ModelsPath);
        Dictionary<string, EggPhoto> gallery = [];
        bool learned = false;
        foreach (var name in names.Distinct())
        {
            if (rows.FirstOrDefault(r => r.Evidence == name) is not { } row) continue;
            var path = Path.Combine(Path.GetDirectoryName(file)!, name);
            try
            {
                if (new FileInfo(path) is not { Exists: true, Length: > 0 and <= 2000000 }) continue;
                var bytes = await File.ReadAllBytesAsync(path, cancel).ConfigureAwait(false);
                var photo = gallery[name] = photos.Read(bytes, row.EggName, cancel);
                learned |= row.EggName == null && photo.EggName != null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _log.Add("egg.historyError", e.GetType().Name, failure: true);
            }
        }
        if (learned)
        {
            lock (_eggLock)
            {
                var latest = _eggHistory[file];
                var updated = latest.Select(r => r.EggName == null && r.Evidence is { } key &&
                    gallery.TryGetValue(key, out var photo) && photo.EggName != null
                    ? r with { EggName = photo.EggName } : r).ToArray();
                if (!updated.SequenceEqual(latest)) SaveEggs(file, updated, null, null, []);
            }
        }
        return gallery;
    }

    private static bool ValidEvidence(string? name) => name is { Length: 36 } && name.EndsWith(".jpg", StringComparison.Ordinal)
        && Guid.TryParseExact(name[..32], "N", out _);

    private string EggEvidence(JsonElement body)
    {
        string file = EggFile;
        var name = ReadString(body, "name");
        if (!ValidEvidence(name) || !HistoryFor(file).Any(r => r.Evidence == name)) throw new DataError("error.job");
        var path = Path.Combine(Path.GetDirectoryName(file)!, name);
        if (new FileInfo(path) is not { Exists: true, Length: <= 2000000 }) throw new DataError("egg.historyError");
        return "data:image/jpeg;base64," + Convert.ToBase64String(File.ReadAllBytes(path));
    }

    private bool SkipEgg(JsonElement body)
    {
        var view = _engine.View(false, false);
        if (view.Plugin != EggActivity.Spec.Id || view.State != RunState.Running ||
            view.RunId != body.GetProperty("runId").GetInt64() || view.Live.ActiveLine is not { } id ||
            id != ReadString(body, "id") || CurrentEggs is not { } activity) return false;
        activity.SkipCurrent(view.RunId, id);
        return true;
    }

    private (Nest[] Sites, EggResult[] History, DateTime Day) EggCandidates(GameAssets assets, string file)
    {
        var map = KiboCatalog(assets.Atlas.Id);
        var day = DiscoverySnapshot.ScanDay(DateTimeOffset.UtcNow);
        var history = HistoryFor(file).Where(r => r.Map == map.MapId).ToArray();
        var done = history.Where(r => r.Reason == "egg.taken" && DiscoverySnapshot.ScanDay(r.Time) == day)
            .Select(r => r.Id).ToHashSet();
        var sites = EggTargets.Today(map, assets.Atlas, Discoveries(), day);
        return (sites.Where(s => !done.Contains(s.Id)).ToArray(), history, day);
    }

    // Only rank the first transfer. A previous receipt cannot authorize flight or replace a fix.
    private WorldPoint? RecentEggPosition(string file, string mapId) =>
        HistoryFor(file).FirstOrDefault() is { Reason: "egg.taken", Error: <= 1.5 } last &&
        last.Map == mapId && (DateTimeOffset.UtcNow - last.Time).TotalSeconds is >= 0 and < 90 ? last.Measured : null;

    private object EggPreview(JsonElement body)
    {
        string id = ReadString(body, "mapId");
        if (!GameLibrary.Supported(id)) throw new DataError("error.job");
        var target = _library.AssetsFor(id);
        var file = EggFile;
        var (sites, history, day) = EggCandidates(target, file);
        var ids = body.TryGetProperty("targets", out var values) ? values.Deserialize<string[]>()?.ToHashSet() : null;
        var selected = sites.Where(n => ids?.Contains(n.Id) ?? !n.Suspect).ToArray();
        var state = _engine.View(false, false);
        var plan = state is { Plugin: "egg", State: RunState.Running or RunState.Paused } &&
            CurrentEggs is { } active && active.MapId == id ?
            active.Stops.Where(p => sites.Any(s => s.Id == p.Nest.Id)).ToArray() :
            EggPlanner.Plan(target, selected, RecentEggPosition(file, id));
        return new
        {
            mapId = id, day = day.ToString("yyyy-MM-dd"), sites,
            history = history.Take(100).Select(r => new { result = r, today = DiscoverySnapshot.ScanDay(r.Time) == day }),
            stops = plan.Select(p => new
            {
                p.Nest.Id, p.Preferred.Seconds, p.Direct.Narrow, p.Direct.SideEntry, connect = p.Connection != null,
                path = p.Preferred.Route.Points.Select(w => w.Position).Distinct()
            })
        };
    }

    private IActivity StartEggs(Job job, GameSession game, GameAssets target)
    {
        string file = EggFile;
        var (sites, _, day) = EggCandidates(target, file);
        if (job.Targets != null && job.Targets.Except(EggTargets.Sites(KiboCatalog(job.Category)).Select(n => n.Id)).Any())
            throw new DataError("error.job");
        var selected = sites.Where(s => (!s.Suspect || job.Rescan) && (job.Targets == null || job.Targets.Contains(s.Id)));
        var rank = EggPlanner.Prepare(target, selected.ToArray());
        var names = IsJapanese ? ReadJapaneseNames() : null;
        EggStop[] Plan(WorldPoint? from)
        {
            var plan = rank(from);
            if (names == null) return plan;
            EggLeg Localize(EggLeg leg) => leg with { Route = JapaneseClient.ForPatrol(leg.Route, names) };
            return [.. plan.Select(stop => stop with { Direct = Localize(stop.Direct),
                Alternate = stop.Alternate == null ? null : Localize(stop.Alternate) })];
        }
        var activity = new EggActivity(game, target.Atlas, Plan(RecentEggPosition(file, job.Category)), day,
            _text("task.egg"), BundledGameContent, (row, image) => RecordEgg(file, row, image), Plan);
        _eggs = new(activity);
        return activity;
    }
}
