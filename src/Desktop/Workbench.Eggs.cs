using System.Text.Json;
using Apap.Games.AzurPromilia;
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
                    foreach (var item in old.Skip(999))
                        if (ValidEvidence(item.Evidence)) File.Delete(Path.Combine(folder, item.Evidence!));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
                {
                    _log.Add("egg.historyError", e.GetType().Name, failure: true);
                }
            });
        }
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

    private object EggPreview(JsonElement body)
    {
        string id = ReadString(body, "mapId");
        if (!GameLibrary.Supported(id)) throw new DataError("error.job");
        var target = _library.AssetsFor(id);
        var (sites, history, day) = EggCandidates(target, EggFile);
        var ids = body.TryGetProperty("targets", out var values) ? values.Deserialize<string[]>()?.ToHashSet() : null;
        var selected = sites.Where(n => ids?.Contains(n.Id) ?? !n.Suspect).ToArray();
        var state = _engine.View(false, false);
        var plan = state is { Plugin: "egg", State: RunState.Running or RunState.Paused } &&
            CurrentEggs is { } active && active.MapId == id ?
            active.Stops.Where(p => sites.Any(s => s.Id == p.Nest.Id)).ToArray() :
            EggPlanner.Plan(target, selected);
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
        var plan = EggPlanner.Plan(target, selected.ToArray());
        if (IsJapanese)
        {
            var names = ReadJapaneseNames();
            EggLeg Localize(EggLeg leg) => leg with { Route = JapaneseClient.ForPatrol(leg.Route, names) };
            plan = [.. plan.Select(stop => stop with { Direct = Localize(stop.Direct),
                Alternate = stop.Alternate == null ? null : Localize(stop.Alternate) })];
        }
        var activity = new EggActivity(game, target.Atlas, plan, day, _text("task.egg"),
            BundledGameContent, (row, image) => RecordEgg(file, row, image));
        _eggs = new(activity);
        return activity;
    }
}
