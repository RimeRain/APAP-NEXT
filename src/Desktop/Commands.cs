using Apap.Games.AzurPromilia;
using Apap.Plugins.Patrol;
using Apap.Plugins.Rewards;
using Apap.Plugins.Home;
using Apap.Windows;

namespace Apap.Desktop;

internal sealed partial class Workbench
{
    private string? _chosenExe;
    private CancellationTokenSource? _preview;
    private CancellationTokenSource? _mapDownload;
    private volatile AtlasProgress? _mapProgress;

    private async Task<bool> DownloadMap(string id, string source, CancellationToken cancel)
    {
        using var local = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        lock (_control)
        {
            if (_mapDownload != null) throw new DataError("atlas.busy");
            _mapDownload = local;
        }
        try
        {
            if (_engine.Active) throw new DataError("settings.running");
            if (_library.Workshop.Active("map").Any()) throw new DataError("atlas.workshop");
            var png = await AtlasDownload.FetchAsync(_root, id, source, value => _mapProgress = value, local.Token);
            await _changes.WaitAsync(local.Token);
            try
            {
                local.Token.ThrowIfCancellationRequested();
                if (_engine.Active) throw new DataError("settings.running");
                _library.InstallDownload(id, png);
                return true;
            }
            finally { _changes.Release(); }
        }
        catch (OperationCanceledException) when (local.IsCancellationRequested) { return false; }
        finally
        {
            lock (_control)
            {
                _mapProgress = null;
                _mapDownload = null;
            }
        }
    }

    private static T Body<T>(JsonElement value) => value.Deserialize<T>(JsonFile.Options) ?? throw new DataError("error.json");
    private static string ReadString(JsonElement obj, string field) => obj.GetProperty(field).GetString() ?? "";

    public async Task<object?> InvokeAsync(string command, JsonElement body, string? file, int intent, CancellationToken cancel)
    {
        switch (command)
        {
            case "downloadMap": return await DownloadMap(ReadString(body, "id"), ReadString(body, "source"), cancel);
            case "mapProgress": return _mapProgress;
            case "cancelMap":
                lock (_control) _mapDownload?.Cancel();
                return true;
            case "pause":
            case "stop":
            case "resume":
            case "ping": return Snapshot(false);
            case "windows": return GameDevice.Windows();
            case "openData": GameDevice.OpenDirectory(_root); return true;
            case "chooseExe":
                if (file != null) _chosenExe = file;
                return file;
            case "cycles": return _journal.Cycles(DateOnly.FromDateTime(DateTime.Now.AddHours(-4)));
            case "lastPatrol": return _journal.LastFinished(Patrol.Spec.Id);
            case "flowLogs": return _journal.FlowLogs(body.GetProperty("id").GetGuid(), body.GetProperty("page").GetInt32());
            case "history":
                return _journal.History(body.GetProperty("page").GetInt32(), body.GetProperty("size").GetInt32());
            case "kiboCatalog": return KiboCatalog(ReadString(body, "mapId"));
            case "kiboDetail": return KiboDetail(ReadString(body, "mapId"), body.GetProperty("id").GetInt64());
            case "discoveries":
                return MappedDiscoveries(body.GetProperty("page").GetInt32(), body.GetProperty("size").GetInt32());
            case "track":
                return _journal.Track(body.GetProperty("id").GetInt64(),
                    body.TryGetProperty("before", out var before) ? before.GetInt64() : null);
            case "preview":
                using (var local = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                {
                    lock (_control)
                    {
                        _preview?.Cancel();
                        _preview = local;
                    }
                    try
                    {
                        var input = Body<Route>(body.GetProperty("route"));
                        var assets = _library.AssetsFor(input.MapId);
                        var route = input.Checked(assets.Atlas, editing: true);
                        return new GroundPlanner(assets.Atlas, route, assets.NavMesh).Plan(route, local.Token);
                    }
                    finally
                    {
                        lock (_control) if (_preview == local) _preview = null;
                    }
                }
        }

        if (file != null && command is "exportRoute" or "exportPack" or "exportPlaylist" or "exportWorkflow" or "diagnostics")
        {
            string full = Path.GetFullPath(file);
            if (full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                full.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
                throw new DataError("storage.invalidPath");
        }

        await _changes.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            cancel.ThrowIfCancellationRequested();
            string Id() => ReadString(body, "id");
            string Ver() => ReadString(body, "version");
            double Scale() => body.GetProperty("metersPerPixel").GetDouble();
            var workshop = _library.Workshop;
            if (_engine.Active && command is "chooseMap" or "selectMap" or "calibrate" or "install" or "activate" or "rollback"
                or "unsubscribe" or "importPack" or "settings") throw new DataError("settings.running");

            switch (command)
            {
                case "init":
                    return new
                    {
                        Settings = _settings, _library.Atlas, Atlases = _library.Atlases(), _library.PreferredRoute, Routes = _library.Routes(),
                        Plugins, Snapshot = Snapshot(false),
                        Version = VersionText, DataRoot = _root,
                        Cycles = _journal.Cycles(DateOnly.FromDateTime(DateTime.Now.AddHours(-4)))
                    };
                case "settings":
                    var next = Body<Settings>(body.GetProperty("settings"));
                    if (!string.IsNullOrWhiteSpace(next.GameExe) && next.GameExe != _settings.GameExe && next.GameExe != _chosenExe)
                        throw new DataError("settings.exe");
                    return SaveSettings(next);
                case "selectMap":
                    _library.SelectMap(Id());
                    return new { _library.Atlas, Atlases = _library.Atlases(), _library.PreferredRoute, Routes = _library.Routes() };
                case "chooseMap": return file == null ? null : _library.ImportMap(file, Scale(), Ver());
                case "calibrate": return _library.Calibrate(Scale(), Ver());
                case "routes": return _library.Routes();
                case "route": return _library.Get(Id(), editing: true);
                case "saveRoute":
                    var route = Body<Route>(body.GetProperty("route"));
                    bool asCopy = body.GetProperty("asCopy").GetBoolean();
                    if (!asCopy && _engine.UsesRoute(route.Id)) throw new DataError("route.running");
                    return _library.Save(route, asCopy);
                case "deleteRoute":
                    if (_engine.UsesRoute(Id())) throw new DataError("route.running");
                    _library.Delete(Id(), body.TryGetProperty("baseHash", out var hash) ? hash.GetString() : null);
                    return true;
                case "importRoute":
                    return file == null ? null : _library.Save(JsonFile.Read<Route>(file), true);
                case "exportWorkflow":
                    if (file == null) return null;
                    if (!string.Equals(Path.GetExtension(file), ".json", StringComparison.OrdinalIgnoreCase))
                        throw new DataError("wf.badFile");
                    JsonFile.Save(file, body);
                    return file;
                case "exportPlaylist":
                    if (file != null) _library.ExportPlaylist(Body<Job[]>(body.GetProperty("jobs")), file);
                    return file;
                case "exportRoute":
                    if (file != null) _library.Export(Id(), file);
                    return file;
                case "start":
                    var workflow = body.TryGetProperty("workflow", out var flow) ? Body<Workflow>(flow) : null;
                    if (workflow?.Shutdown > 0 && file != "confirmed") throw new DataError("wf.cancelledPower");
                    Start(Body<Job[]>(body.GetProperty("jobs")), intent, workflow);
                    return Snapshot(false);
                case "mark":
                    var position = Body<WorldPoint>(body.GetProperty("position"));
                    var markAtlas = body.TryGetProperty("mapId", out var map) && map.ValueKind == JsonValueKind.String
                        ? _library.AssetsFor(map.GetString()!).Atlas : _library.Atlas;
                    if (!markAtlas.Contains(position)) throw new DataError("route.bounds");
                    string note = ReadString(body, "detail").Trim();
                    return _journal.Mark("discovery.manual", position, markAtlas.Id, "local",
                        note[..Math.Min(note.Length, 512)]);
                case "deleteMark":
                    return _journal.DeleteMark(body.GetProperty("id").GetInt64());
                case "diagnostics":
                    if (file != null)
                    {
                        var packs = workshop.Items().Where(i => i.Active != "").Select(i => new { i.Id, i.Active });
                        _diagnostics.Export(file, body.GetProperty("images").GetInt32(), _engine.View(),
                            _settings, _library.Atlas, _device.Status, VersionText, packs, _text);
                    }
                    return file;
                case "workshop":
                    if (!body.GetProperty("refresh").GetBoolean()) return workshop.Items();
                    if (_engine.Active) throw new DataError("settings.running");
                    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(35));
                        await workshop.RefreshAsync(_settings.CatalogUrl, timeout.Token).ConfigureAwait(false);
                    }
                    break;
                case "install":
                    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(150));
                        await workshop.SubscribeAsync(Id(), timeout.Token).ConfigureAwait(false);
                    }
                    break;
                case "activate": workshop.Activate(Id(), Ver()); break;
                case "unsubscribe": workshop.Unsubscribe(Id()); break;
                case "rollback": workshop.Rollback(Id()); break;
                case "playlist": return _library.Playlist(Id());
                case "importPack":
                    if (file == null) return null;
                    workshop.Import(file);
                    _log.Add("pack.imported");
                    break;
                case "exportPack":
                    if (file != null) workshop.Export(Id(), Ver(), file);
                    return file;
                default: throw new DataError("error.command");
            }
            _library.Reload();
            return workshop.Items();
        }
        finally { _changes.Release(); }
    }
}
