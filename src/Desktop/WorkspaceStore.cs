using System.Globalization;
using System.IO;
using System.Text.Json;
using APAPNext.Core.Storage;
using APAPNext.Games.AzurPromilia;
using APAPNext.Games.AzurPromilia.Perception;
using APAPNext.Games.AzurPromilia.Combat;
using APAPNext.Games.AzurPromilia.Navigation;
using APAPNext.Tasks;

namespace APAPNext.Desktop;

internal sealed class WorkspaceStore(string root)
{
    public string Root => root;
    public AppDb Open() => new(Path.Combine(root, "apap.db"));

    private static string Text(JsonElement request, string key) =>
        request.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()! : throw new InvalidDataException($"缺少字符串字段：{key}");

    private static T Choice<T>(string text) where T : struct, Enum =>
        Enum.GetNames<T>().Contains(text) ? Enum.Parse<T>(text) : throw new InvalidDataException("选项无效");

    public object Execute(string command, JsonElement request)
    {
        switch (command)
        {
            case "listConfigs" or "loadConfig" or "validateConfig" or "saveUserConfig" or "importConfig":
                return Config(command, request);
            case "reviewDiscovery":
                TaskPlan.Fields(request, "version", "requestId", "type", "id", "review");
                if (request.TryGetProperty("id", out var discoveryId) && discoveryId.ValueKind == JsonValueKind.Number &&
                    discoveryId.TryGetInt64(out long rowId) && rowId > 0)
                {
                    using var db = Open();
                    if (db.ReviewDiscovery(rowId, Text(request, "review"))) return true;
                }
                throw new InvalidDataException("发现编号或审核状态无效");
            case "getDiscovery":
                if (request.TryGetProperty("id", out var target) && target.ValueKind == JsonValueKind.Number &&
                    target.TryGetInt64(out long wanted) && wanted > 0)
                {
                    using var db = Open();
                    return db.Discoveries(wanted).SingleOrDefault() ?? throw new InvalidDataException("记录已不存在");
                }
                throw new InvalidDataException("发现编号无效");
            case "listDiscoveries":
                using (var db = Open())
                {
                    var folder = Environment.GetEnvironmentVariable("APAP_MAP_DIR") ?? Path.Combine(root, "maps");
                    return db.Discoveries().GroupBy(r => r.MapId)
                        .SelectMany(g => EggGroups.Attach(g, WorldMap.ReadSites(folder, g.Key), g.Key == "felis" ? 3.2768 : 3.900952))
                        .OrderByDescending(r => r.Id).ToArray();
                }
            case "listTaskRuns":
                using (var db = Open()) return db.Runs();
            case "listDailySnapshots":
                var date = Text(request, "date");
                var region = Text(request, "region").Trim();
                var status = Text(request, "status");
                using (var db = Open())
                    return db.Snapshots(date == "" ? null : DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                        region == "" ? null : region, status == "" ? null : Choice<ReviewStatus>(status))
                        .Select(row => new { row.Id, row.Item.Date, row.Item.Region, row.Item.PointId, row.Item.TpId,
                            row.Item.X, row.Item.Y, status = row.Item.Status.ToString(), row.Item.Note }).ToArray();
            case "reviewDailySnapshot":
                var note = Text(request, "note");
                if (note.Length > 2000 || !request.TryGetProperty("id", out var key) || key.ValueKind != JsonValueKind.Number
                    || !key.TryGetInt64(out var id) || id <= 0)
                    throw new InvalidDataException("记录编号无效或备注超过 2000 字");
                using (var db = Open())
                    return db.Review(id, Choice<ReviewStatus>(Text(request, "status")), note)
                        ? true : throw new InvalidDataException("截图记录不存在");
            default: throw new InvalidDataException("不支持的请求");
        }
    }

    private JsonConfigStore Collection(string kind)
    {
        if (kind is not ("routes" or "rotations" or "daily-chests")) throw new InvalidDataException("配置类别无效");
        var folder = Path.Combine(root, kind);
        if (Directory.Exists(folder) && File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("配置目录不能是链接");
        return new JsonConfigStore(Path.Combine(folder, "built-in"), folder);
    }

    public string Load(string kind, ConfigOrigin origin, string name) =>
        Collection(kind).Load<JsonElement>(origin, name).GetRawText();

    private object Config(string command, JsonElement request)
    {
        var kind = Text(request, "kind");
        var store = Collection(kind);
        if (command == "listConfigs")
            return Enum.GetValues<ConfigOrigin>().SelectMany(origin => store.Names(origin)
                .Select(name => new { origin = origin.ToString(), name })).ToArray();
        if (command == "loadConfig")
            return store.Load<JsonElement>(Choice<ConfigOrigin>(Text(request, "origin")), Text(request, "name")).GetRawText();

        var json = Text(request, "json");
        if (json.Length > 512_000) throw new InvalidDataException("配置超过 512000 字符");
        switch (kind)
        {
            case "routes": RouteSchema.Parse(json); break;
            case "rotations": CombatRotation.Parse(json); break;
            case "daily-chests": DailyChestManifest.Parse(json); break;
        }
        if (command == "validateConfig") return true;
        var filename = Text(request, "name");
        using var document = JsonDocument.Parse(json);
        if (command == "importConfig") return store.Import(filename, document.RootElement);
        store.Save(filename, document.RootElement);
        return filename;
    }

    public byte[] ReadImage(long id)
    {
        using var db = Open();
        var item = db.SnapshotImage(id);
        var path = DailyChestManifest.CapturePath(root, item.Date, item.PointId);
        if (!Path.GetRelativePath(root, path).Equals(item.RelativePath.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("截图索引不匹配");
        for (var part = path; part != root; part = Path.GetDirectoryName(part)!)
            if (File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException("拒绝链接");
        using var file = File.OpenRead(path);
        if (file.Length is < 3 or > 16 * 1024 * 1024) throw new InvalidDataException("截图大小无效");
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        if (bytes is not [0xff, 0xd8, 0xff, ..]) throw new InvalidDataException("截图格式无效");
        return bytes;
    }
}
