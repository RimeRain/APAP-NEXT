using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using ApapNext.Core;
using ApapNext.Games.AzurPromilia;
using ApapNext.Plugins.DailyClaim;
using ApapNext.Plugins.Patrol;
using ApapNext.Windows;

namespace ApapNext.Desktop;

public sealed record WaypointTerrainCheck(int Index, bool Walkable, string Surface);

public sealed class DesktopHost : IDisposable
{
    private static readonly Regex SafeLocaleRegex = new("^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*$", RegexOptions.Compiled);

    private readonly string _dataDir;
    private readonly string _configPath;
    private readonly RunHistoryStore _history;
    private readonly FrameSlot _frameSlot = new();
    private readonly TaskRunner _runner = new();
    private readonly RunEpochGuard _epochGuard = new();
    private readonly CombatInterruptState _combatState;
    private readonly MinimapPoseTracker _poseTracker = new();
    private readonly FrameStabilityGate _stabilityGate = new();
    private readonly TemplateCatalog _templates = new();
    private readonly OcrLexicon _ocrLexicon = AzurOcrCatalog.CreateDefaultLexicon();
    private LocalOcrReader _ocr;
    private readonly ScreenClassifier _classifier = new();
    private Dictionary<string, IPluginTask> _plugins = new(StringComparer.Ordinal);
    private readonly object _stopGate = new();

    public WorkshopCatalog Workshop { get; }
    public SproutValleyTerrainMap? TerrainMap { get; }
    public SproutValleyElevationMap? ElevationMap { get; }

    private WindowTarget? _window;
    private WindowCapturer? _capturer;
    private InputSender? _input;
    private IntentExecutor? _executor;
    private PanicAndKeyWatchdog? _watchdog;
    private TaskQueue? _activeQueue;
    private long _activeRunId;
    private string? _activePluginId;
    private long _lastOcrFrameSeq = -1;
    private long _lastOcrTickMs;
    private string? _lastOcrText;
    private string _lastScreen = AzurScreens.Unknown;
    private string _lastIntent = "Idle";
    private double _playerX;
    private double _playerY;
    private double _playerHeadingRad;
    private long _lastPoseTickMs;
    private IReadOnlyList<WaypointTerrainCheck>? _draftValidation;

    public AppConfig Config { get; private set; }

    public DesktopHost(string? dataDir = null)
    {
        _dataDir = dataDir ?? Path.Combine(AppContext.BaseDirectory, "data");
        _configPath = Path.Combine(_dataDir, "config.json");
        Config = AppConfigStore.Load(_configPath);
        _runner.Blackbox.Enabled = Config.DiagnosticsEnabled;
        _history = new RunHistoryStore(Path.Combine(_dataDir, "history.db"));
        _combatState = new CombatInterruptState(_epochGuard);

        var assetsRoot = ResolveAssetsRoot();
        Workshop = new WorkshopCatalog(Path.Combine(assetsRoot, "workshop", "builtin"), Path.Combine(_dataDir, "workshop"));
        TerrainMap = SproutValleyTerrainMap.TryLoadFromPng(Path.Combine(assetsRoot, "maps", "nav2d_sprout_valley.png"));
        ElevationMap = SproutValleyElevationMap.TryLoadFromFile(Path.Combine(assetsRoot, "maps", "sprout_valley_elevation.json"));

        _ocr = new LocalOcrReader(MapOcrLanguageTag(Config.ClientLocale));
        ApplyLocaleConfig();
        LoadTemplates();
        RegisterScreenRules();
        RebuildPlugins();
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

    private static string SanitizeLocale(string? locale) =>
        !string.IsNullOrWhiteSpace(locale) && SafeLocaleRegex.IsMatch(locale.Trim())
            ? locale.Trim()
            : TemplateCatalog.DefaultLocale;

    private static string MapOcrLanguageTag(string clientLocale) => SanitizeLocale(clientLocale) switch
    {
        "zh-CN" => "zh-Hans-CN",
        "zh-TW" => "zh-Hant-TW",
        var tag => tag
    };

    private void ApplyLocaleConfig()
    {
        var assetsRoot = ResolveAssetsRoot();
        var uiLocale = SanitizeLocale(Config.UiLocale);
        var clientLocale = SanitizeLocale(Config.ClientLocale);

        UiTextCatalog.Shared.ActiveLocale = uiLocale;
        _templates.ActiveLocale = clientLocale;
        _ocrLexicon.ActiveLocale = clientLocale;

        var uiPath = Path.Combine(assetsRoot, "i18n", $"{uiLocale}.json");
        if (WorkshopCatalog.IsSubPathOf(assetsRoot, uiPath) && File.Exists(uiPath))
        {
            try { UiTextCatalog.Shared.LoadJson(uiLocale, File.ReadAllText(uiPath)); } catch { }
        }

        var ocrPath = Path.Combine(assetsRoot, "locales", clientLocale, "ocr.json");
        if (WorkshopCatalog.IsSubPathOf(assetsRoot, ocrPath) && File.Exists(ocrPath))
        {
            try { _ocrLexicon.LoadJson(File.ReadAllText(ocrPath), clientLocale); } catch { }
        }
    }

    private void LoadTemplates()
    {
        var clientLocale = SanitizeLocale(Config.ClientLocale);
        var dir = !string.IsNullOrWhiteSpace(Config.TemplatesDir)
            ? Config.TemplatesDir
            : Path.Combine(ResolveAssetsRoot(), "templates");
        TemplateAssetLoader.LoadDirectory(dir, _templates, clientLocale);
    }

    private string GetPluginSetting(string pluginId, string key, string fallback)
    {
        if (Config.PluginSettings is not null &&
            Config.PluginSettings.TryGetValue(pluginId, out var map) &&
            map.TryGetValue(key, out var val) &&
            !string.IsNullOrWhiteSpace(val))
        {
            return val.Trim();
        }
        return fallback;
    }

    private void RebuildPlugins()
    {
        var route = LoadCurrentRoute();
        var patrolId = "azur.patrol.sprout-valley";
        var arrivalRadius = double.TryParse(
            GetPluginSetting(patrolId, "arrivalRadius", "3.0"),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out var r) ? r : 3.0;
        var maxLaps = int.TryParse(
            GetPluginSetting(patrolId, "maxLaps", "0"),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var laps) ? laps : 0;

        var dailyId = "azur.daily.claim";
        var claimMail = !string.Equals(GetPluginSetting(dailyId, "claimMail", "true"), "false", StringComparison.OrdinalIgnoreCase);
        var claimDaily = !string.Equals(GetPluginSetting(dailyId, "claimDaily", "true"), "false", StringComparison.OrdinalIgnoreCase);

        IPluginTask[] list =
        {
            new SproutValleyPatrolPlugin(route, arrivalRadius, maxLaps),
            new DailyClaimPlugin(_ocrLexicon, claimMail: claimMail, claimDaily: claimDaily)
        };
        _plugins = list.ToDictionary(p => p.Metadata.Id, StringComparer.Ordinal);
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
            ExclusiveTextMatcher.Matches(text, _ocrLexicon.GetTerms(AzurOcrCatalog.KeyMenuScreen)));

        _classifier.AddRule(AzurScreens.BigMap, 30, (frame, _) =>
            _templates.Match("screen_bigmap", frame).Found);

        _classifier.AddRule(AzurScreens.World, 15, (frame, _) =>
        {
            if (_templates.Match("char_button", frame, thresholdOverride: 0.75).Found ||
                _templates.Match("f_break_1080p", frame, thresholdOverride: 0.75).Found ||
                _templates.Match("lockon_star", frame, thresholdOverride: 0.75).Found)
                return true;
            var hpRect = AzurHudLayout.PlayerHpBar.ToClientRect(frame.Width, frame.Height);
            return FrameMetrics.ComputeColorRatio(frame, hpRect, (b, g, r) => g > 110 && g > r + 15, strideStep: 2) > 0.03;
        });
    }

    public void UpdateConfig(AppConfig config)
    {
        Config = config with
        {
            ClientLocale = SanitizeLocale(config.ClientLocale),
            UiLocale = SanitizeLocale(config.UiLocale),
            TaskQueue = config.TaskQueue ?? Config.TaskQueue,
            PluginSettings = config.PluginSettings ?? Config.PluginSettings
        };
        _runner.Blackbox.Enabled = Config.DiagnosticsEnabled;
        _ocr = new LocalOcrReader(MapOcrLanguageTag(Config.ClientLocale));
        ApplyLocaleConfig();
        AppConfigStore.Save(_configPath, Config);
        LoadTemplates();
        RebuildPlugins();
    }

    public void SaveQueue(IReadOnlyList<TaskQueueItem> items)
    {
        var sanitized = items
            .Where(i => !string.IsNullOrWhiteSpace(i.PluginId) && _plugins.ContainsKey(i.PluginId))
            .ToList();
        Config = Config with { TaskQueue = sanitized };
        AppConfigStore.Save(_configPath, Config);
    }

    public bool SavePluginSettings(string pluginId, Dictionary<string, string> values)
    {
        if (string.IsNullOrWhiteSpace(pluginId) || !_plugins.ContainsKey(pluginId))
            return false;

        var next = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        if (Config.PluginSettings is not null)
        {
            foreach (var kv in Config.PluginSettings)
                next[kv.Key] = new Dictionary<string, string>(kv.Value, StringComparer.Ordinal);
        }
        next[pluginId] = new Dictionary<string, string>(values, StringComparer.Ordinal);
        Config = Config with { PluginSettings = next };
        AppConfigStore.Save(_configPath, Config);
        RebuildPlugins();
        return true;
    }

    public bool StartPlugin(string pluginId)
    {
        if (!_plugins.ContainsKey(pluginId))
            return false;
        return StartRunSequence(new[] { new TaskQueueItem(pluginId, Enabled: true) });
    }

    public bool StartQueue(IReadOnlyList<TaskQueueItem>? items = null)
    {
        if (items is not null)
            SaveQueue(items);
        var queueItems = Config.TaskQueue ?? new List<TaskQueueItem>();
        return StartRunSequence(queueItems);
    }

    private bool StartRunSequence(IReadOnlyList<TaskQueueItem> items)
    {
        var validItems = items.Where(i => _plugins.ContainsKey(i.PluginId)).ToList();
        var queue = new TaskQueue(validItems, crashSkipThreshold: 3);
        if (queue.IsFinished || queue.CurrentPluginId is null || !_plugins.ContainsKey(queue.CurrentPluginId))
            return false;

        Stop("Restarted");
        RebuildPlugins();
        var firstPlugin = _plugins[queue.CurrentPluginId];
        var runEpoch = _epochGuard.Advance();
        firstPlugin.Reset();
        _stabilityGate.Reset();
        _activeQueue = queue;
        _activePluginId = queue.CurrentPluginId;
        _lastOcrFrameSeq = -1;
        _lastOcrText = null;
        _lastPoseTickMs = Environment.TickCount64;

        var route = LoadCurrentRoute();
        if (route.Count > 0)
        {
            _playerX = route[0].X;
            _playerY = route[0].Y;
            _poseTracker.SetBigMapAnchor(_playerX, _playerY, _lastPoseTickMs);
        }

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

        _activeRunId = _history.RecordStart(_activePluginId);
        _capturer.StartLoop(Config.TargetFps);
        _watchdog.Start();

        _runner.Start(
            _ =>
            {
                if (!_epochGuard.IsCurrent(runEpoch) || _activeQueue is null || _activeQueue.IsFinished)
                    return new TaskStepResult(MadeProgress: false, Completed: true);

                var currentId = _activeQueue.CurrentPluginId;
                if (currentId is null || !_plugins.TryGetValue(currentId, out var plugin))
                    return new TaskStepResult(MadeProgress: false, Completed: true);

                var frame = _frameSlot.Latest;
                var nowMs = Environment.TickCount64;
                if (frame is not null)
                {
                    _stabilityGate.Observe(frame);
                    if (frame.Sequence != _lastOcrFrameSeq && _ocr.IsReady && nowMs - _lastOcrTickMs >= 600)
                    {
                        _lastOcrFrameSeq = frame.Sequence;
                        _lastOcrTickMs = nowMs;
                        _lastOcrText = _ocr.ReadText(frame);
                    }
                }

                var screen = _classifier.Classify(frame, _lastOcrText, fallbackScreen: AzurScreens.Unknown);
                _lastScreen = screen;

                if (frame is not null && string.Equals(screen, AzurScreens.World, StringComparison.Ordinal))
                {
                    var hud = CombatSignals.ReadSnapshot(frame);
                    if (hud.LikelyInCombat)
                    {
                        if (!_combatState.InCombat)
                        {
                            _executor?.StopMovement(AzurActionBindings.KeyW, Config.BackgroundInput);
                            _combatState.EnterCombat(0, _playerX, _playerY, 0);
                            runEpoch = _combatState.CombatEpoch;
                        }
                        var combatDecision = CombatPolicy.Decide(new CombatSnapshot(
                            InCombat: true,
                            SettlementVisible: false,
                            DodgePromptVisible: hud.LowHealth,
                            SynergyPromptVisible: false,
                            ActiveSlot: 0,
                            ActiveSkillReady: true,
                            ActiveUltimateReady: false));
                        _lastIntent = $"Combat:{combatDecision.Action}";
                        _runner.Blackbox.Record("Combat", _lastIntent);
                        DispatchCombat(combatDecision);
                        return new TaskStepResult(MadeProgress: true);
                    }
                    else if (_combatState.InCombat)
                    {
                        if (_combatState.TryExitCombat(runEpoch, _playerX, _playerY, 40.0, out bool _))
                            runEpoch = _epochGuard.Current;
                    }
                }

                TaskStepResult result;
                PluginActionIntent intent;
                try
                {
                    var ctx = new PluginTickContext(frame, screen, _lastOcrText, _playerX, _playerY, _playerHeadingRad);
                    result = plugin.EvaluateStep(ctx, out intent);
                }
                catch (Exception ex)
                {
                    _input?.ReleaseAllHeldInputs();
                    _executor?.StopMovement(AzurActionBindings.KeyW, Config.BackgroundInput);
                    _runner.Blackbox.Record("PluginCrash", $"{currentId}: {ex.Message}");
                    if (_activeQueue.NotifyCrash())
                    {
                        FinishCurrentHistory("SkippedAfterCrash");
                        if (!AdvanceQueueToActivePlugin())
                            return new TaskStepResult(MadeProgress: false, Completed: true);
                        _lastIntent = $"Skipped:{currentId}";
                    }
                    else
                    {
                        plugin.Reset();
                        _lastIntent = $"RetryAfterCrash:{currentId}";
                    }
                    return new TaskStepResult(MadeProgress: false);
                }

                if (result.MadeProgress)
                    _activeQueue.NotifyProgress();

                _lastIntent = $"{intent.Kind}:{intent.TargetScreen ?? intent.Note ?? ""}";
                _runner.Blackbox.Record("Intent", $"{screen} -> {_lastIntent}");

                if (_epochGuard.IsCurrent(runEpoch))
                    DispatchIntent(intent, nowMs);

                if (result.Completed)
                {
                    _input?.ReleaseAllHeldInputs();
                    _executor?.StopMovement(AzurActionBindings.KeyW, Config.BackgroundInput);
                    FinishCurrentHistory("Completed");
                    _activeQueue.NotifyCompleted();
                    if (!AdvanceQueueToActivePlugin())
                        return new TaskStepResult(MadeProgress: true, Completed: true);
                    return new TaskStepResult(MadeProgress: true, Completed: false);
                }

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

    private void FinishCurrentHistory(string outcome)
    {
        if (_activeRunId > 0)
        {
            _history.RecordEnd(_activeRunId, outcome);
            _activeRunId = 0;
        }
    }

    private bool AdvanceQueueToActivePlugin()
    {
        if (_activeQueue is null || _activeQueue.IsFinished || _activeQueue.CurrentPluginId is null)
        {
            _activePluginId = null;
            return false;
        }
        var nextId = _activeQueue.CurrentPluginId;
        if (!_plugins.TryGetValue(nextId, out var nextPlugin))
        {
            _activePluginId = null;
            return false;
        }
        nextPlugin.Reset();
        _activePluginId = nextId;
        _activeRunId = _history.RecordStart(nextId);
        _runner.Blackbox.Record("Queue", $"Advanced to {nextId}");
        return true;
    }

    private void DispatchCombat(CombatDecision decision)
    {
        if (_executor is null) return;
        switch (decision.Action)
        {
            case CombatActionKind.Dodge: _executor.ExecuteKeyTap(0x10, Config.BackgroundInput); break;
            case CombatActionKind.CastSkill: _executor.ExecuteKeyTap(0x45, Config.BackgroundInput); break;
            case CombatActionKind.CastUltimate: _executor.ExecuteKeyTap(0x51, Config.BackgroundInput); break;
            case CombatActionKind.NormalAttack: _executor.ExecuteClick(0.5, 0.5, Config.BackgroundInput); break;
            case CombatActionKind.DismissSettlement: _executor.ExecuteKeyTap(AzurActionBindings.KeyEscape, Config.BackgroundInput); break;
        }
    }

    private void DispatchIntent(PluginActionIntent intent, long nowMs)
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
                var turn = intent.TurnDeltaRad ?? 0.0;
                _executor.ApplySteering(turn, intent.MoveForward, AzurActionBindings.KeyW, Config.BackgroundInput);
                UpdateDeadReckoningPose(turn, intent.MoveForward, nowMs);
                break;
            case "SoftDismiss":
                _executor.StopMovement(AzurActionBindings.KeyW, Config.BackgroundInput);
                _executor.ExecuteKeyTap(AzurActionBindings.KeyEscape, Config.BackgroundInput);
                break;
            case "ClickClaim":
                _executor.StopMovement(AzurActionBindings.KeyW, Config.BackgroundInput);
                var claimFrame = _frameSlot.Latest;
                if (claimFrame is not null)
                {
                    var m = _templates.Match("btn_claim_all", claimFrame, thresholdOverride: 0.78);
                    if (m.Found && claimFrame.Width > 0 && claimFrame.Height > 0)
                    {
                        _executor.ExecuteClick(m.Center.X / (double)claimFrame.Width, m.Center.Y / (double)claimFrame.Height, Config.BackgroundInput);
                        break;
                    }
                }
                _executor.ExecuteClick(0.84, 0.88, Config.BackgroundInput);
                break;
            default:
                _executor.StopMovement(AzurActionBindings.KeyW, Config.BackgroundInput);
                break;
        }
    }

    private void UpdateDeadReckoningPose(double turnDeltaRad, bool moveForward, long nowMs)
    {
        var dtSec = Math.Clamp((nowMs - _lastPoseTickMs) / 1000.0, 0.01, 0.5);
        _lastPoseTickMs = nowMs;
        _playerHeadingRad = MinimapSteering.WrapAngle(_playerHeadingRad + Math.Clamp(turnDeltaRad, -0.35, 0.35));
        if (!moveForward) return;

        var stepMeters = 5.5 * dtSec;
        var nextX = _playerX + Math.Cos(_playerHeadingRad) * stepMeters;
        var nextY = _playerY + Math.Sin(_playerHeadingRad) * stepMeters;

        if (TerrainMap is not null)
        {
            var cell = SproutValleyMapProjection.WorldToGrid(nextX, nextY);
            if (!TerrainMap.IsWalkable(cell.X, cell.Y))
                return;
        }

        var obs = _poseTracker.Update(new PoseObservation(nextX, nextY, 0.85, nowMs));
        if (obs.Accepted)
        {
            _playerX = obs.WorldX;
            _playerY = obs.WorldZ;
        }
    }

    public void Stop(string outcome = "Stopped")
    {
        lock (_stopGate)
        {
            _epochGuard.Advance();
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
            FinishCurrentHistory(outcome);
        }
    }

    public IReadOnlyList<WaypointTerrainCheck> ValidateWaypoints(IReadOnlyList<Waypoint> waypoints)
    {
        var checks = new List<WaypointTerrainCheck>(waypoints.Count);
        for (var i = 0; i < waypoints.Count; i++)
        {
            if (TerrainMap is null)
            {
                checks.Add(new WaypointTerrainCheck(i, true, "Unknown"));
                continue;
            }
            var cell = SproutValleyMapProjection.WorldToGrid(waypoints[i].X, waypoints[i].Y);
            var surface = TerrainMap.GetTerrain(cell.X, cell.Y);
            checks.Add(new WaypointTerrainCheck(i, TerrainMap.IsWalkable(cell.X, cell.Y), surface.ToString()));
        }
        _draftValidation = checks;
        return checks;
    }

    public IReadOnlyList<Waypoint> PlanAndSaveRoute(IReadOnlyList<Waypoint> anchors)
    {
        var planned = TerrainMap is not null
            ? RouteTracker.PlanGroundRoute(anchors, TerrainMap)
            : anchors;
        SaveRoute(planned);
        return planned;
    }

    public bool ActivateWorkshopPack(string packId)
    {
        if (!Workshop.TryLoadPackRoute(packId, out var waypoints))
            return false;
        Config = Config with { ActiveWorkshopPackId = packId };
        AppConfigStore.Save(_configPath, Config);
        SaveRoute(waypoints);
        return true;
    }

    public void SaveRoute(IReadOnlyList<Waypoint> waypoints)
    {
        var routePath = Path.Combine(_dataDir, "routes", "sprout_valley.json");
        var dir = Path.GetDirectoryName(routePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(routePath, JsonSerializer.Serialize(waypoints, new JsonSerializerOptions { WriteIndented = true }));
        _draftValidation = null;
        RebuildPlugins();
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
            terrainLoaded = TerrainMap is not null,
            currentScreen = _lastScreen,
            lastIntent = _lastIntent,
            queue = _activeQueue?.Snapshot(_runner.State == RunState.Running),
            entries = _runner.Blackbox.Snapshot()
        };
        File.WriteAllText(path, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
        return path;
    }

    public string BuildStatusJson()
    {
        var currentRoute = LoadCurrentRoute();
        var queueSnapshot = _activeQueue is not null
            ? _activeQueue.Snapshot(_runner.State == RunState.Running)
            : new TaskQueue(Config.TaskQueue ?? new List<TaskQueueItem>()).Snapshot(active: false);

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
            pluginSettings = Config.PluginSettings ?? new Dictionary<string, Dictionary<string, string>>(),
            queue = queueSnapshot,
            plugins = _plugins.Values.Select(p => p.Metadata).ToArray(),
            history = _history.GetRecent(10),
            waypoints = currentRoute,
            waypointValidation = _draftValidation ?? ValidateWaypoints(currentRoute),
            activeWorkshopPackId = Config.ActiveWorkshopPackId,
            workshopPacks = Workshop.ListPacks()
        };
        return JsonSerializer.Serialize(payload);
    }

    public void Dispose() => Stop("AppClosed");
}
