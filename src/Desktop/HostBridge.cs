using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using APAPNext.Games.AzurPromilia;
using Microsoft.Web.WebView2.Core;

namespace APAPNext.Desktop;

internal sealed class HostBridge(CaptureController controller, WorkspaceStore store)
{
    private readonly SemaphoreSlim serial = new(1);
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    public const string Host = "apap.example";
    public const string Home = $"https://{Host}/index.html";

    public async void Receive(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (sender is not CoreWebView2 core || e.Source != Home) return;
        var json = e.WebMessageAsJson;
        if (json.Length > 3_100_000) return;
        JsonDocument message;
        try { message = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false }); }
        catch (JsonException) { return; }
        using var lifetime = message;
        var request = message.RootElement;
        if (request.ValueKind != JsonValueKind.Object ||
            !request.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out var number) || number != 1 ||
            !request.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String) return;
        switch (type.GetString())
        {
            case "start": controller.Start(); return;
            case "anchor": if (!controller.Busy) controller.Monitor?.Anchor(); return;
            case "stop": await controller.StopAsync("已停止"); return;
            case "panic": await controller.StopAsync("急停"); return;
            case "export": _ = controller.ExportAsync(); return;
            case "hello": break;
            default:
                if (!request.TryGetProperty("requestId", out var id) || id.ValueKind != JsonValueKind.Number ||
                    !id.TryGetInt32(out var requestId) || requestId <= 0) return;
                var response = await Reply(type.GetString()!, requestId, request);
                Post(core, response);
                return;
        }

        Post(core, JsonSerializer.Serialize(new
        {
            version = 1, type = "host.ready", greeting = "Hello World!", runId = controller.Runner.ActiveRunId,
            smoke = Environment.GetCommandLineArgs().Contains("--smoke")
        }));
    }

    private static void Post(CoreWebView2 core, string payload)
    {
        try { if (core.Source == Home) core.PostWebMessageAsJson(payload); }
        catch (Exception ex) when (ex is InvalidOperationException or COMException) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    private async Task<string> Reply(string command, int requestId, JsonElement request)
    {
        string Success(object result) => JsonSerializer.Serialize(new { version = 1, type = "host.reply", requestId, command, result }, Web);
        bool acquired = false;
        try
        {
            if (command is "taskStop" or "stopTask")
            {
                TaskPlan.Fields(request, "type", "version", "requestId");
                await controller.StopTaskAsync();
                return Success(true);
            }
            if (command is "taskStart" or "startTask" or "detectMap" or "switchMap")
            {
                if (command is "detectMap" or "switchMap")
                    TaskPlan.Fields(request, "version", "type", "requestId");
                if (!serial.Wait(0)) throw new InvalidDataException("工作区忙，请稍后重试");
                acquired = true;
                await controller.StartTaskAsync(store, request);
                return Success(true);
            }
            // History loads on map mount. It owns a separate SQLite connection and must not
            // reserve the task/configuration gate during the initial handshake.
            if (command is "listDiscoveries" or "getDiscovery")
                return await Task.Run(() => Success(store.Execute(command, request)));
            await serial.WaitAsync();
            acquired = true;
            if (controller.Busy && command is "setMap" or "saveUserConfig" or "importConfig")
                throw new InvalidDataException("请先停止任务");
            if (command != "setMap")
            {
                var result = await Task.Run(() => Success(store.Execute(command, request)));
                if (command == "reviewDiscovery")
                    controller.ApplyReview(request.GetProperty("id").GetInt64(), request.GetProperty("review").GetString()!);
                return result;
            }
            if (!request.TryGetProperty("mapId", out var key) || key.ValueKind != JsonValueKind.String ||
                key.GetString() is not ("felis" or "sprout_valley")) throw new InvalidDataException("未知地图");
            var map = await Task.Run(() => WorldMap.Load(key.GetString()!));
            controller.SetMap(map);
            return Success(map.Id);
        }
        catch (Exception ex)
        {
            var error = ex switch
            {
                JsonException j => $"配置无效：{j.Path} {j.Message}",
                NotSupportedException when command is "validateConfig" or "saveUserConfig" or "importConfig" =>
                    "无法识别步骤，请检查路线的 type 或排招的 op 字段",
                FormatException when command == "listDailySnapshots" => "日期格式应为 yyyy-MM-dd",
                InvalidDataException => ex.Message,
                FileNotFoundException => "未找到配置或地图资源",
                ArgumentException => "请使用有效的 .json 文件名或参数",
                _ => $"操作失败：{ex.GetType().Name}"
            };
            return JsonSerializer.Serialize(new { version = 1, type = "host.reply", requestId, command, error });
        }
        finally { if (acquired) serial.Release(); }
    }
}
