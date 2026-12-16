using System.IO;
using System.Text.Json;
using APAPNext.Core.Storage;
using APAPNext.Games.AzurPromilia.Combat;
using APAPNext.Games.AzurPromilia.Flight;
using APAPNext.Games.AzurPromilia.Navigation;
using APAPNext.Tasks;

namespace APAPNext.Desktop;

internal sealed record TaskPlan(string Id, RouteSchema[] Routes, CombatRotation? Rotation,
    FlightSpeedRef? Speed, DailyChestManifest? Manifest, string? Destination, ushort? MountKey, bool AutoAnchor)
{
    public bool TerrainBoost { get; init; }
    public bool ScanPulse { get; init; }
    public bool Escape { get; init; }
    public string[] Names { get; init; } = [];
    public RouteSchema? Route => Routes.FirstOrDefault();
    public static void Fields(JsonElement request, params string[] allowed)
    {
        if (request.ValueKind != JsonValueKind.Object || request.EnumerateObject().Any(p => !allowed.Contains(p.Name)))
            throw new InvalidDataException("任务参数无效");
    }

    private static string Text(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()! : throw new InvalidDataException($"缺少任务参数：{key}");

    public static TaskPlan Parse(JsonElement request, string mapId, Func<string, ConfigOrigin, string, string> load,
        Func<FlightSpeedRef> loadSpeed)
    {
        var id = Text(request, "taskId");
        var entry = TaskCatalog.Entries.SingleOrDefault(e => e.Id == id) ?? throw new InvalidDataException("未知任务");
        List<string> fields = ["version", "type", "requestId", "taskId"];
        if (entry.RequiresRoute) fields.AddRange(["route", "routes", "rotation", "mountKey", "terrainBoost", "escape"]);
        if (entry.RequiresRoute || entry.RequiresManifest) fields.Add("autoAnchor");
        if (entry.RequiresManifest) fields.Add("manifest");
        if (id == "patrol") fields.Add("scanPulse");
        if (id == "menu") fields.Add("destination");
        Fields(request, [.. fields]);

        bool autoAnchor = !request.TryGetProperty("autoAnchor", out var auto) || auto.ValueKind switch
        {
            JsonValueKind.True => true, JsonValueKind.False => false,
            _ => throw new InvalidDataException("autoAnchor 必须为布尔值")
        };
        bool Flag(string key) => request.TryGetProperty(key, out var flag) && (flag.ValueKind switch
        {
            JsonValueKind.True => true, JsonValueKind.False => false,
            _ => throw new InvalidDataException($"{key} 必须为布尔值")
        });
        ushort? mount = (request.TryGetProperty("mountKey", out _) ? Text(request, "mountKey") : "T") switch
        {
            "None" or "" => null, "Tab" => 9, "Space" => 32,
            [var c] when char.IsAsciiLetterOrDigit(c) => char.ToUpperInvariant(c),
            _ => throw new InvalidDataException("mountKey 无效")
        };

        T Read<T>(string key, string kind, string label, Func<string, T> parse, JsonElement? item = null)
        {
            var file = item ?? (request.TryGetProperty(key, out var value) ? value : throw new InvalidDataException($"请选择{label}"));
            Fields(file, "name", "origin");
            var name = Text(file, "name");
            var origin = Text(file, "origin");
            if (!Enum.GetNames<ConfigOrigin>().Contains(origin) || name.Length is <= 5 or > 255 ||
                !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || name.IndexOfAny(['/', '\\', ':']) >= 0)
                throw new InvalidDataException($"{label}来源或文件名无效");
            try { return parse(load(kind, Enum.Parse<ConfigOrigin>(origin), name)); }
            catch (Exception ex) { throw new InvalidDataException($"{label}不存在或格式无效：{name}", ex); }
        }

        RouteSchema[] routes = [];
        if (request.TryGetProperty("routes", out var list))
        {
            if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() is < 1 or > 128)
                throw new InvalidDataException("routes 需要 1–128 条路线");
            routes = list.EnumerateArray().Select(item => Read("route", "routes", "路线", RouteSchema.Parse, item)).ToArray();
        }
        else if (entry.RequiresRoute) routes = [Read("route", "routes", "路线", RouteSchema.Parse)];
        // Old clients sent the last selected rotation even for scan-only patrols.
        var rotation = entry.RequiresRotation
            ? Read("rotation", "rotations", "排招表", CombatRotation.Parse) : null;
        var manifest = entry.RequiresManifest ? Read("manifest", "daily-chests", "宝箱清单", DailyChestManifest.Parse) : null;
        var destination = id == "menu" ? Text(request, "destination") : null;
        if (destination != null && (destination.Length is 0 or > 96 || destination.Any(c => !char.IsLetterOrDigit(c) && c is not ('_' or '-'))))
            throw new InvalidDataException("请输入有效的目标页面名");
        if (rotation?.Steps.Any(s => s is CombatRotation.HeavyAttack { HoldMs: > 14900 }) == true)
            throw new InvalidDataException("重击时长不能超过 14900 毫秒");
        if (manifest?.Points.Count == 0) throw new InvalidDataException("宝箱清单没有观测点");
        foreach (var point in manifest?.Points ?? [])
        {
            if (point.MapId != mapId || point.Approach == null)
                throw new InvalidDataException($"{point.PointId} 需要当前地图的 mapId 和地面目标 approach");
            CheckPitch(point.PitchResetAction);
        }
        FlightSpeedRef? speed = null;
        if (routes.Length != 0)
        {
            if (routes.Any(r => r.MapId != mapId)) throw new InvalidDataException("路线与当前地图不符");
            foreach (var shot in routes.SelectMany(r => r.Steps).OfType<ObserveSnapshot>()) CheckPitch(shot.PitchResetPreset);
            try { speed = loadSpeed(); speed.Validate(); }
            catch (Exception ex) { throw new InvalidDataException("缺少或无效的飞行速度参考 flight_speed_reference.json", ex); }
        }
        foreach (var route in routes.DefaultIfEmpty()) TaskCatalog.Validate(id, route, speed, rotation, manifest, destination);
        return new(id, routes, rotation, speed, manifest, destination, mount, autoAnchor)
        {
            TerrainBoost = Flag("terrainBoost") && autoAnchor,
            ScanPulse = id == "patrol" && (!request.TryGetProperty("scanPulse", out _) || Flag("scanPulse")),
            Escape = Flag("escape") && autoAnchor,
            Names = routes.Length == 0 ? [] : list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Select(r => Text(r, "name")).ToArray()
                : [Text(request.GetProperty("route"), "name")]
        };
    }

    private static void CheckPitch(string preset)
    {
        if (preset is not ("level" or "level_down_200ms" or "keep")) throw new InvalidDataException("未知俯仰预设");
    }
}
