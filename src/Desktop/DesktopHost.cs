using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ApapNext.Core;
using ApapNext.Games.AzurPromilia;
using ApapNext.Plugins.DailyClaim;
using ApapNext.Plugins.Patrol;
using ApapNext.Windows;

namespace ApapNext.Desktop;

public sealed class DesktopHost : IDisposable
{
    private readonly string _dataDir;
    private readonly string _configPath;
    private readonly RunHistoryStore _history;
    private readonly FrameSlot _frameSlot = new();
    private readonly TaskRunner _runner = new();
    private readonly TemplateCatalog _templates = new();
    private readonly OcrLexicon _ocrLexicon = AzurOcrCatalog.CreateDefaultLexicon();
    private LocalOcrReader _ocr;
    private readonly ScreenClassifier _classifier = new();
    private readonly Dictionary<string, IPluginTask> _plugins;

    public WorkshopCatalog Workshop { get; }

    public SproutValleyElevationMap? ElevationMap { get; }

    private WindowTarget? _window;
    private WindowCapturer? _capturer;
    private InputSender? _input;
    private IntentExecutor? _executor;
    private PanicAndKeyWatchdog? _watchdog;
    private long _activeRunId;
    private string? _activePluginId;
    private long _lastOcrFrameSeq = -1;
    private long _lastOcrTickMs;
    private readonly object _stopGate = new();
    private string? _lastOcrText;

    private string _lastScreen = AzurScreens.Unknown;

    private string _lastIntent = "Idle";

    public AppConfig Config { get; private set; }

    public DesktopHost(string? dataDir = null)
    {
        _dataDir = dataDir ?? Path.Combine(AppContext.BaseDirectory, "data");
        _configPath = Path.Combine(_dataDir, "config.json");
        Config = AppConfigStore.Load(_configPath);
        _runner.Blackbox.Enabled = Config.DiagnosticsEnabled;
        _history = new RunHistoryStore(Path.Combine(_dataDir, "history.db"));

        Workshop = new WorkshopCatalog(Path.Combine(ResolveAssetsRoot(), "workshop", "builtin"), Path.Combine(_dataDir, "workshop"));

        ElevationMap = SproutValleyElevationMap.TryLoadFromFile(Path.Combine(ResolveAssetsRoot(), "maps", "sprout_valley_elevation.json"));

        _ocr = new LocalOcrReader(MapOcrLanguageTag(Config.ClientLocale));
        ApplyLocaleConfig();
        LoadTemplates();
        RegisterScreenRules();

        IPluginTask[] list = { new SproutValleyPatrolPlugin(), new DailyClaimPlugin(_ocrLexicon) };
        _plugins = list.ToDictionary(p => p.Metadata.Id, StringComparer.Ordinal);
    }

    private static string ResolveAssetsRoot()
    {
        var cur = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && cur is not null; i++)
        {
            var candidate = Path.Combine(cur.FullName, "assets");
            if (Directory.Exists(candidate)) return candidate;
            cur = cur.Parent;
        }
        return Path.Combine(AppContext.BaseDirectory, "assets");
    }

    private static string MapOcrLanguageTag(string clientLocale) => clientLocale switch
    {
        "zh-CN" => "zh-Hans-CN",
        "zh-TW" => "zh-Hant-TW",
        _ => string.IsNullOrWhiteSpace(clientLocale) ? "zh-Hans-CN" : clientLocale
    };

    private void ApplyLocaleConfig()
    {
        var assetsRoot = ResolveAssetsRoot();
        UiTextCatalog.Shared.ActiveLocale = Config.UiLocale;
        _templates.ActiveLocale = Config.ClientLocale;
        _ocrLexicon.ActiveLocale = Config.ClientLocale;

        var uiPath = Path.Combine(assetsRoot, "i18n", $"{Config.UiLocale}.json");
        if (File.Exists(uiPath))
        {
            try { UiTextCatalog.Shared.LoadJson(Config.UiLocale, File.ReadAllText(uiPath)); } catch { }
        }

        var ocrPath = Path.Combine(assetsRoot, "locales", Config.ClientLocale, "ocr.json");
        if (File.Exists(ocrPath))
        {
            try { _ocrLexicon.LoadJson(File.ReadAllText(ocrPath), Config.ClientLocale); } catch { }
        }
    }

    private void LoadTemplates()
    {
        var dir = !string.IsNullOrWhiteSpace(Config.TemplatesDir)
            ? Config.TemplatesDir
            : Path.Combine(ResolveAssetsRoot(), "templates");
        TemplateAssetLoader.LoadDirectory(dir, _templates, Config.ClientLocale);
    }

    private void RegisterScreenRules()
    {
        _classifier.AddRule(AzurScreens.Popup, 50, (frame, text) =>
            _templates.Match("popup_close", frame).Found ||
            ExclusiveTextMatcher.Matches(text, _ocrLexicon.GetTerms(AzurOcrCatalog.KeyPopupClose)));

        _classifier.AddRule(AzurScreens.Mail, 45, (frame, text) =>
            _templates.Match("screen_mail", frame).Found ||
            ExclusiveTextMatcher.Matches(text, _ocrLexicon.GetTerms(AzurOcrCatalog.KeyMailScreen)));

        _classifier.AddRule(AzurScreens.DailyTasks, 45, (frame, text) =>
            _templates.Match("screen_daily", frame).Found ||
            ExclusiveTextMatcher.Matches(text, _ocrLexicon.GetTerms(AzurOcrCatalog.KeyDailyScreen)));

        _classifier.AddRule(AzurScreens.MainMenu, 35, (frame, text) =>
            _templates.Match("esc_menu_close_x", frame, thresholdOverride: 0.78).Found ||
            _templates.Match("screen_menu", frame).Found ||
            ExclusiveTextMatcher.Matches(text, _ocrLexicon.GetTerms(AzurOcrCatalog.KeyMenuScreen)));

        _classifier.AddRule(AzurScreens.BigMap, 30, (frame, _) =>
            _templates.Match("screen_bigmap", frame).Found);

        _classifier.AddRule(AzurScreens.World, 15, (frame, _) =>
        {
            if (_templates.Match("char_button", frame, thresholdOverride: 0.75).Found ||
                _templates.Match("f_break_1080p", frame, thresholdOverride: 0.75).Found ||
                _templates.Match("lockon_star", frame, thresholdOverride: 0.75).Found ||
                _templates.Match("hud_minimap", frame).Found)
                return true;
            var hpRect = AzurHudLayout.PlayerHpBar.ToClientRect(frame.Width, frame.Height);
            return FrameMetrics.ComputeColorRatio(frame, hpRect, (b, g, r) => g > 110 && g > r + 15, strideStep: 2) > 0.03;
        });
    }

    public void UpdateConfig(AppConfig config)
    {
        Config = config;
        _runner.Blackbox.Enabled = config.DiagnosticsEnabled;
        _ocr = new LocalOcrReader(MapOcrLanguageTag(config.ClientLocale));
        ApplyLocaleConfig();
        AppConfigStore.Save(_configPath, config);
        LoadTemplates();
    }

    public bool StartPlugin(string pluginId)
    {
        if (!_plugins.TryGetValue(pluginId, out var plugin))
            return false;

        Stop("Restarted");
        plugin.Reset();
        _activePluginId = pluginId;
        _lastOcrFrameSeq = -1;
        _lastOcrText = null;

        _window = new WindowTarget(Config.WindowTitle);
        if (!Config.BackgroundInput)
        {
            _window.TryBringToForeground();
            System.Threading.Thread.Sleep(150);
        }
        _input = new InputSender(_window);
        _executor = new IntentExecutor(_input);
        _capturer = new WindowCapturer(_window, _frameSlot);
        _watchdog = new PanicAndKeyWatchdog(_input, _window, () => Stop("PanicHotkey"), Config.PanicVirtualKey);

        _activeRunId = _history.RecordStart(pluginId);
        _capturer.StartLoop(Config.TargetFps);
        _watchdog.Start();

        _runner.Start(
            _ =>
            {
                var frame = _frameSlot.Latest;
                var nowMs = Environment.TickCount64;
                if (frame is not null && frame.Sequence != _lastOcrFrameSeq && _ocr.IsReady && nowMs - _lastOcrTickMs >= 600)
                {
                    _lastOcrFrameSeq = frame.Sequence;
                    _lastOcrTickMs = nowMs;
                    _lastOcrText = _ocr.ReadText(frame);
                }

                var screen = _classifier.Classify(frame, _lastOcrText, fallbackScreen: AzurScreens.Unknown);
                _lastScreen = screen;
                var ctx = new PluginTickContext(frame, screen, ObservedText: _lastOcrText);
                var result = plugin.EvaluateStep(ctx, out var intent);
                _lastIntent = $"{intent.Kind}:{intent.TargetScreen ?? intent.Note ?? ""}";
                _runner.Blackbox.Record("Intent", $"{screen} -> {_lastIntent}");
                DispatchIntent(intent);
                return result;
            },
            (level, stuckKey) =>
            {
                _executor?.StopMovement(AzurActionBindings.KeyW, Config.BackgroundInput);
                _runner.Blackbox.Record("Recover", $"{stuckKey} -> {level}");
                if (level == RecoveryLevel.SoftDismiss)
                    _executor?.ExecuteKeyTap(AzurActionBindings.KeyEscape, Config.BackgroundInput);
            });

        return true;
    }

    private void DispatchIntent(PluginActionIntent intent)
    {
        if (_executor is null) return;
        switch (intent.Kind)
        {
            case "NavigateScreen":
                _executor.StopMovement(AzurActionBindings.KeyW, Config.BackgroundInput);
                if (!string.IsNullOrEmpty(intent.TransitionId) &&
                    AzurActionBindings.TryGetTransitionAction(intent.TransitionId, out var spec))
                {
                    if (spec.VirtualKey.HasValue)
                        _executor.ExecuteKeyTap(spec.VirtualKey.Value, Config.BackgroundInput);
                    else if (spec.ClickNx.HasValue && spec.ClickNy.HasValue)
                        _executor.ExecuteClick(spec.ClickNx.Value, spec.ClickNy.Value, Config.BackgroundInput);
                }
                break;
            case "SteerMove":
                _executor.ApplySteering(intent.TurnDeltaRad ?? 0.0, intent.MoveForward, AzurActionBindings.KeyW, Config.BackgroundInput);
                break;
            case "SoftDismiss":
                _executor.StopMovement(AzurActionBindings.KeyW, Config.BackgroundInput);
                _executor.ExecuteKeyTap(AzurActionBindings.KeyEscape, Config.BackgroundInput);
                break;
            case "ClickClaim":
                _executor.StopMovement(AzurActionBindings.KeyW, Config.BackgroundInput);
                _executor.ExecuteClick(0.84, 0.88, Config.BackgroundInput);
                break;
            default:
                _executor.StopMovement(AzurActionBindings.KeyW, Config.BackgroundInput);
                break;
        }
    }

    public void Stop(string outcome = "Stopped")
    {
        lock (_stopGate)
        {
            _input?.ReleaseAllHeldInputs();
            _executor?.StopMovement(AzurActionBindings.KeyW, Config.BackgroundInput);
            _runner.Stop();
            _executor = null;
            _capturer?.Dispose();
            _capturer = null;
            _watchdog?.Dispose();
            _watchdog = null;
            _input?.ReleaseAllHeldInputs();
            _input = null;
            _lastIntent = outcome;

            if (_activeRunId > 0)
            {
                _history.RecordEnd(_activeRunId, outcome);
                _activeRunId = 0;
            }
        }
    }

    public void SaveRoute(IReadOnlyList<Waypoint> waypoints)
    {
        var routePath = Path.Combine(_dataDir, "routes", "sprout_valley.json");
        var dir = Path.GetDirectoryName(routePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(routePath, JsonSerializer.Serialize(waypoints, new JsonSerializerOptions { WriteIndented = true }));
        _plugins["azur.patrol.sprout-valley"] = new SproutValleyPatrolPlugin(waypoints);
    }

    private IReadOnlyList<Waypoint> LoadCurrentRoute()
    {
        var routePath = Path.Combine(_dataDir, "routes", "sprout_valley.json");
        if (File.Exists(routePath))
        {
            try
            {
                var list = JsonSerializer.Deserialize<List<Waypoint>>(File.ReadAllText(routePath));
                if (list is { Count: > 0 }) return list;
            }
            catch { }
        }
        return SproutValleyPatrolPlugin.DefaultSproutValleyRoute;
    }

    public string ExportDiagnostics()
    {
        var exportDir = Path.Combine(_dataDir, "diagnostics");
        Directory.CreateDirectory(exportDir);
        var path = Path.Combine(exportDir, $"blackbox_{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss}.json");
        var payload = new
        {
            exportedUtc = DateTimeOffset.UtcNow,
            state = _runner.State.ToString(),
            activePluginId = _activePluginId,
            frameSequence = _frameSlot.Sequence,
            loadedTemplates = _templates.Count,
            ocrReady = _ocr.IsReady,
            entries = _runner.Blackbox.Snapshot()
        };
        File.WriteAllText(path, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
        return path;
    }

    public string BuildStatusJson()
    {
        var payload = new
        {
            state = _runner.State.ToString(),
            activePluginId = _activePluginId,
            frameSequence = _frameSlot.Sequence,
            captureBackend = _capturer?.ActiveBackend.ToString() ?? "Idle",

            currentScreen = _lastScreen,

            lastIntent = _lastIntent,
            diagnosticsEnabled = _runner.Blackbox.Enabled,
            loadedTemplates = _templates.Count,
            ocrReady = _ocr.IsReady,
            uiLocale = Config.UiLocale,
            clientLocale = Config.ClientLocale,
            config = Config,
            plugins = _plugins.Values.Select(p => p.Metadata).ToArray(),
            history = _history.GetRecent(10),
            waypoints = LoadCurrentRoute(),
            workshopPacks = Workshop.ListPacks()
        };
        return JsonSerializer.Serialize(payload);
    }

    public void Dispose() => Stop("AppClosed");
}



