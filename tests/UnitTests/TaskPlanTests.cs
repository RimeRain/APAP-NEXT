using System.Text.Json;
using APAPNext.Desktop;
using APAPNext.Games.AzurPromilia.Flight;

internal static class TaskPlanTests
{
    public static void Run(Action<bool, string> check)
    {
        const string route = """{"mapId":"felis","steps":[{"type":"GroundMove","x":1,"y":2,"arrivalRadius":5}]}""";
        const string file = """{"origin":"User","name":"a.json"}""";
        string patrol = $$"""{"taskId":"patrol","route":{{file}}}""";
        string daily = $$"""{"taskId":"daily_chest","manifest":{{file}}}""";
        const string point = """{"points":[{"pointId":"one","region":"r","tpId":"t","targetYawDeg":30,"pitchResetAction":"keep","settleMs":100}]}""";
        TaskPlan Parse(string json, string data = route, bool speed = true) => TaskPlan.Parse(
            JsonSerializer.Deserialize<JsonElement>(json), "felis", (_, _, _) => data,
            () => speed ? new FlightSpeedRef(2, 500, 5, 1, DateTimeOffset.UnixEpoch, "median") : throw new FileNotFoundException());
        void Reject(string json, string reason, string data = route, bool speed = true)
        {
            try { Parse(json, data, speed); }
            catch (InvalidDataException ex) { check(ex.Message.Contains(reason), "task rejects " + reason); return; }
            throw new Exception("Unexpected task acceptance: " + json);
        }
        check(Parse($$"""{"taskId":"patrol","route":{{file}},"rotation":{{file}}}""").Rotation == null,
            "scan-only patrol ignores a stale rotation selected in another task");
        check(Parse(patrol).Route?.MapId == "felis", "patrol accepts selected route without rotation");
        check(Parse(patrol) is { AutoAnchor: true, MountKey: 84, Routes.Length: 1 }, "legacy task defaults");
        string disabled = $$"""{"taskId":"patrol","route":{{file}},"scanPulse":false}""";
        check(Parse(patrol).ScanPulse && !Parse(disabled).ScanPulse, "patrol pulse defaults on and can be disabled");
        Reject(disabled.Replace("false", "1"), "scanPulse");
        Reject(disabled.Replace("patrol", "shiny"), "参数无效");
        string queue = $$"""{"taskId":"patrol","routes":[{{file}},{{file}}],"mountKey":"Tab","autoAnchor":false}""";
        check(Parse(queue) is { AutoAnchor: false, MountKey: 9, Routes.Length: 2 }, "multi route request");
        foreach (var (key, code) in new[] { ("Space", 32), ("r", 82), ("0", 48), ("None", 0), ("", 0) })
            check((Parse(queue.Replace("Tab", key)).MountKey ?? 0) == code, $"mount key '{key}'");
        Reject(queue.Replace("Tab", "F12"), "mountKey");
        Reject(queue.Replace("Tab", "中"), "mountKey");
        Reject(queue.Replace("false", "1"), "autoAnchor");
        Reject(queue.Replace($"{file},{file}", ""), "routes");
        Reject(queue.Replace($",{file}", ",null"), "参数无效");
        check(Parse("""{"taskId":"menu","destination":"地图"}""", speed: false).Destination == "地图", "menu needs no flight data");
        Reject("""{"taskId":"other"}""", "未知任务");
        Reject(patrol.Replace("patrol", "shiny"), "排招表");
        Reject(patrol.Replace("a.json", "../a.json"), "文件名无效");
        Reject(patrol.Replace("User", "2"), "来源");
        Reject(patrol.Replace("\"name\"", "\"path\":0,\"name\""), "参数无效");
        Reject(patrol, "飞行速度参考", speed: false);
        Reject(patrol, "当前地图不符", route.Replace("felis", "sprout_valley"));
        Reject("""{"taskId":"menu","destination":"../x"}""", "目标页面名");
        Reject(daily, "没有观测点", """{"points":[]}""");
        Reject(daily, "approach", point);
        var mapped = point.Replace("100}", """100,"mapId":"felis","approach":{"x":1,"y":2,"arrivalRadius":3}}""");
        check(Parse(daily, mapped, false).Manifest?.Points[0].Approach?.X == 1, "daily uses explicit world coordinates");
        check(!Parse(daily.Replace("\"manifest\"", "\"autoAnchor\":false,\"manifest\""), mapped, false).AutoAnchor, "manual daily anchor");
    }
}
