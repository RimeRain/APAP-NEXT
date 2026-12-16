using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Security.Principal;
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
    private readonly MinimapPoseTracker _poseTracker = new(
        baseRadiusMeters: 36.0,
        maxRadiusMeters: 180.0,
        minScore: 0.12,
        maxSpeedMps: 80.0,
        relocalizeThreshold: 4);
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
    private readonly PhaseCorrelateLocalizer? _phaseLocalizer;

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
    private long _lastEscTickMs;
    private long _lastVisualLocTickMs;
    private long _lastVisualFixMs;
    private bool _hasLiveHeadingThisTick;
    private long _cachedWorldHudSeq = -1;
    private bool _cachedWorldHudResult;
    private string _localizationBackend = "DeadReckoning";
    private double _localizationResponse;
    private YawSensitivityLearner _yawLearner = new();
    private int _ocrInFlight;
    private int _locInFlight;
    private readonly object _locGate = new();
    private readonly object _poseGate = new();
    private IReadOnlyList<WaypointTerrainCheck>? _draftValidation;
    private readonly List<Waypoint> _liveTrail = new();
    private readonly object _trailGate = new();
    private int _panicTriggerCount;
    private static readonly bool IsProcessElevated = CheckIsElevated();

    private static bool CheckIsElevated()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    public AppConfig Config { get; private set; }

    public DesktopHost(string? dataDir = null)
    {
        _dataDir = dataDir ?? Path.Combine(AppContext.BaseDirectory, "data");
        _configPath = Path.Combine(_dataDir, "config.json");
        Config = AppConfigStore.Load(_configPath);
        _runner.Blackbox.Enabled = true;
        _history = new RunHistoryStore(Path.Combine(_dataDir, "history.db"));
        _combatState = new CombatInterruptState(_epochGuard);

        var assetsRoot = ResolveAssetsRoot();
        Workshop = new WorkshopCatalog(Path.Combine(assetsRoot, "workshop", "builtin"), Path.Combine(_dataDir, "workshop"));
        TerrainMap = SproutValleyTerrainMap.TryLoadFromPng(Path.Combine(assetsRoot, "maps", "nav2d_sprout_valley.png"));
        ElevationMap = SproutValleyElevationMap.TryLoadFromFile(Path.Combine(assetsRoot, "maps", "sprout_valley_elevation.json"));
        _phaseLocalizer = PhaseCorrelateLocalizer.TryLoadFromBigMap(Path.Combine(assetsRoot, "maps", "sprout_valley.png"));

        _ocr = new LocalOcrReader(MapOcrLanguageTag(Config.ClientLocale));
        ApplyLocaleConfig();
        LoadTemplates();
        RegisterScreenRules();
        RebuildPlugins();
        EnsureGlobalPanicWatchdog();
    }

    private void EnsureGlobalPanicWatchdog()
    {
        if (_watchdog is not null) return;
        var w = new WindowTarget(Config.WindowTitle);
        var inp = new InputSender(w);
        _watchdog = new PanicAndKeyWatchdog(inp, w, () =>
        {
            System.Threading.Interlocked.Increment(ref _panicTriggerCount);
            Stop("PanicHotkey");
            EnsureGlobalPanicWatchdog();
        }, Config.PanicVirtualKey);
        _watchdog.Start();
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
        var enableSprint = string.Equals(
            GetPluginSetting(patrolId, "enableSprint", "false"),
            "true",
            StringComparison.OrdinalIgnoreCase);

        var dailyId = "azur.daily.claim";
        var claimMail = !string.Equals(GetPluginSetting(dailyId, "claimMail", "true"), "false", StringComparison.OrdinalIgnoreCase);
        var claimDaily = !string.Equals(GetPluginSetting(dailyId, "claimDaily", "true"), "false", StringComparison.OrdinalIgnoreCase);

        IPluginTask[] list =
        {
            new SproutValleyPatrolPlugin(route, arrivalRadius, maxLaps, enableSprint: enableSprint),
            new DailyClaimPlugin(_ocrLexicon, claimMail: claimMail, claimDaily: claimDaily)
        };
        _plugins = list.ToDictionary(p => p.Metadata.Id, StringComparer.Ordinal);
    }

    private bool IsWorldHud(FramePacket frame)
    {
        if (frame.Sequence == _cachedWorldHudSeq)
            return _cachedWorldHudResult;

        var result = ComputeIsWorldHud(frame);
        _cachedWorldHudSeq = frame.Sequence;
        _cachedWorldHudResult = result;
        return result;
    }

    private bool ComputeIsWorldHud(FramePacket frame)
    {
        if (_templates.Match("world_esc_icon_core", frame, thresholdOverride: 0.78).Found)
            return true;

        var hpRect = AzurHudLayout.PlayerHpBar.ToClientRect(frame.Width, frame.Height);
        if (FrameMetrics.ComputeColorRatio(frame, hpRect, (b, g, r) => g > 110 && g > r + 15, strideStep: 2) > 0.02)
            return true;

        var mmRect = AzurHudLayout.Minimap.ToClientRect(frame.Width, frame.Height);
        var mmNonBlack = FrameMetrics.ComputeColorRatio(frame, mmRect, (b, g, r) => b > 30 || g > 30 || r > 30, strideStep: 3);
        var centerArrowRect = new PixelRect(
            (int)(PhaseCorrelateLocalizer.MinimapCenterRatioX * frame.Width) - 18,
            (int)(PhaseCorrelateLocalizer.MinimapCenterRatioY * frame.Height) - 18,
            36, 36);
        var arrowWhite = FrameMetrics.ComputeColorRatio(frame, centerArrowRect, (b, g, r) => b > 170 && g > 170 && r > 160, strideStep: 1);
        if (mmNonBlack > 0.25 && arrowWhite > 0.004)
            return true;

        return _templates.Match("char_button", frame, thresholdOverride: 0.72).Found ||
               _templates.Match("f_break_1080p", frame, thresholdOverride: 0.75).Found ||
               _templates.Match("lockon_star", frame, thresholdOverride: 0.75).Found;
    }

    private void RegisterScreenRules()
    {
        _classifier.AddRule(AzurScreens.Popup, 50, (frame, text) =>
            _templates.Match("popup_close", frame).Found ||
            (!IsWorldHud(frame) && ExclusiveTextMatcher.Matches(text, _ocrLexicon.GetTerms(AzurOcrCatalog.KeyPopupClose))));

        _classifier.AddRule(AzurScreens.Mail, 45, (frame, text) =>
            _templates.Match("screen_mail", frame).Found ||
            (!IsWorldHud(frame) && ExclusiveTextMatcher.Matches(text, _ocrLexicon.GetTerms(AzurOcrCatalog.KeyMailScreen))));

        _classifier.AddRule(AzurScreens.DailyTasks, 45, (frame, text) =>
            _templates.Match("screen_daily", frame).Found ||
            (!IsWorldHud(frame) && ExclusiveTextMatcher.Matches(text, _ocrLexicon.GetTerms(AzurOcrCatalog.KeyDailyScreen))));

        _classifier.AddRule(AzurScreens.MainMenu, 35, (frame, text) =>
            _templates.Match("esc_menu_close_x", frame, thresholdOverride: 0.85).Found ||
            (!IsWorldHud(frame) && ExclusiveTextMatcher.Matches(text, _ocrLexicon.GetTerms(AzurOcrCatalog.KeyMenuScreen))));

        _classifier.AddRule(AzurScreens.BigMap, 30, (frame, _) =>
            _templates.Match("screen_bigmap", frame).Found);

        _classifier.AddRule(AzurScreens.World, 15, (frame, _) => IsWorldHud(frame));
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
        _runner.Blackbox.Enabled = true;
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
        _yawLearner = new YawSensitivityLearner(
            Config.YawPixelsPerDegree,
            preCalibrated: Config.YawPixelsPerDegree >= YawSensitivityLearner.MinPixelsPerDegree);
        _capturer = new WindowCapturer(_window, _frameSlot);
        _watchdog?.Dispose();
        _watchdog = new PanicAndKeyWatchdog(_input, _window, () =>
        {
            System.Threading.Interlocked.Increment(ref _panicTriggerCount);
            Stop("PanicHotkey");
            EnsureGlobalPanicWatchdog();
        }, Config.PanicVirtualKey);

        lock (_trailGate)
        {
            _liveTrail.Clear();
            _liveTrail.Add(new Waypoint(Math.Round(_playerX, 1), Math.Round(_playerY, 1), "start"));
        }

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
                if (frame is null)
                {
                    _lastScreen = AzurScreens.Unknown;
                    _lastIntent = "WaitingFrame";
                    return new TaskStepResult(MadeProgress: false);
                }

                _stabilityGate.Observe(frame);
                var ocrIntervalMs = string.Equals(_lastScreen, AzurScreens.World, StringComparison.Ordinal) ? 2000 : 600;
                if (frame.Sequence != _lastOcrFrameSeq && _ocr.IsReady && nowMs - _lastOcrTickMs >= ocrIntervalMs &&
                    System.Threading.Interlocked.CompareExchange(ref _ocrInFlight, 1, 0) == 0)
                {
                    _lastOcrFrameSeq = frame.Sequence;
                    _lastOcrTickMs = nowMs;
                    var ocrFrame = frame;
                    System.Threading.Tasks.Task.Run(() =>
                    {
                        try { _lastOcrText = _ocr.ReadText(ocrFrame); }
                        catch { }
                        finally { System.Threading.Interlocked.Exchange(ref _ocrInFlight, 0); }
                    });
                }

                var screen = _classifier.Classify(frame, _lastOcrText, fallbackScreen: AzurScreens.Unknown);
                if (!string.Equals(screen, _lastScreen, StringComparison.Ordinal))
                {
                    var escScore = _templates.Match("world_esc_icon_core", frame, thresholdOverride: 0.0).Score;
                    _runner.Blackbox.Record("Screen", $"{_lastScreen} -> {screen} (seq={frame.Sequence} {frame.Width}x{frame.Height} cap={_capturer?.ActiveBackend} worldEsc={escScore:F2} fg={_window?.IsForeground})");
                }
                _lastScreen = screen;

                _hasLiveHeadingThisTick = false;
                if (frame is not null && _phaseLocalizer is { IsReady: true } &&
                    string.Equals(screen, AzurScreens.World, StringComparison.Ordinal))
                {
                    var headingRad = _phaseLocalizer.EstimateHeading(frame);
                    if (headingRad.HasValue)
                    {
                        _hasLiveHeadingThisTick = true;
                        _playerHeadingRad = MinimapSteering.WrapAngle(headingRad.Value);
                        if (_yawLearner.ObserveHeading(_playerHeadingRad, nowMs))
                            _runner.Blackbox.Record("YawCalib", $"ppd={_yawLearner.PixelsPerDegree:F2} samples={_yawLearner.SampleCount} cal={_yawLearner.IsCalibrated}");
                    }

                    if (nowMs - _lastVisualLocTickMs >= 250 &&
                        System.Threading.Interlocked.CompareExchange(ref _locInFlight, 1, 0) == 0)
                    {
                        _lastVisualLocTickMs = nowMs;
                        var locFrame = frame;
                        var priorX = _playerX;
                        var priorY = _playerY;
                        System.Threading.Tasks.Task.Run(() =>
                        {
                            try
                            {
                                lock (_locGate)
                                {
                                    if (_phaseLocalizer is not { IsReady: true }) return;
                                    var fix = _phaseLocalizer.Locate(locFrame, priorX, priorY);
                                    _localizationResponse = fix.Response;
                                    if (fix.Accepted)
                                    {
                                        var fixMs = Environment.TickCount64;
                                        _lastVisualFixMs = fixMs;
                                        bool trackerAccepted;
                                        lock (_poseGate)
                                        {
                                            var fused = _poseTracker.Update(new PoseObservation(fix.WorldX, fix.WorldZ, Math.Clamp(fix.Response, 0.2, 1.0), fixMs));
                                            trackerAccepted = fused.Accepted;
                                            if (fused.Accepted)
                                            {
                                                _playerX = fused.WorldX;
                                                _playerY = fused.WorldZ;
                                                AppendLiveTrail(_playerX, _playerY);
                                            }
                                        }
                                        if (!string.Equals(_localizationBackend, fix.Backend, StringComparison.Ordinal) || !trackerAccepted)
                                            _runner.Blackbox.Record("Loc", $"{fix.Backend} resp={fix.Response:F3} raw=({fix.WorldX:F1},{fix.WorldZ:F1}) prior=({priorX:F1},{priorY:F1}) fused={trackerAccepted}");
                                        _localizationBackend = fix.Backend;
                                    }
                                    else
                                    {
                                        if (!string.Equals(_localizationBackend, "DeadReckoning", StringComparison.Ordinal))
                                            _runner.Blackbox.Record("Loc", $"Miss:{fix.Backend} resp={fix.Response:F3} prior=({priorX:F1},{priorY:F1})");
                                        _localizationBackend = "DeadReckoning";
                                    }
                                }
                            }
                            catch { }
                            finally { System.Threading.Interlocked.Exchange(ref _locInFlight, 0); }
                        });
                    }
                }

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
                _runner.Blackbox.Record("Recover", $"{stuckKey} -> {level}");
                if (string.Equals(_lastScreen, AzurScreens.World, StringComparison.Ordinal) &&
                    stuckKey.StartsWith("patrol_wp_", StringComparison.Ordinal))
                {
                    if (level is RecoveryLevel.Reorient or RecoveryLevel.Relocate)
                        _executor?.Ascend(1.0, Config.BackgroundInput);
                    return;
                }
                _executor?.StopMovement(AzurActionBindings.KeyW, Config.BackgroundInput);
                // Never press Esc blindly in World or Unknown — doing so opens the in-game pause menu.
                if (level == RecoveryLevel.SoftDismiss &&
                    !string.Equals(_lastScreen, AzurScreens.World, StringComparison.Ordinal) &&
                    !string.Equals(_lastScreen, AzurScreens.Unknown, StringComparison.Ordinal))
                {
                    var t = Environment.TickCount64;
                    if (t - _lastEscTickMs >= 1800)
                    {
                        _lastEscTickMs = t;
                        _executor?.ExecuteKeyTap(AzurActionBindings.KeyEscape, Config.BackgroundInput);
                    }
                }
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
            case CombatActionKind.DismissSettlement:
                var nowCombatMs = Environment.TickCount64;
                if (nowCombatMs - _lastEscTickMs >= 1800)
                {
                    _lastEscTickMs = nowCombatMs;
                    _executor.ExecuteKeyTap(AzurActionBindings.KeyEscape, Config.BackgroundInput);
                }
                break;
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
                    {
                        if (spec.VirtualKey.Value == AzurActionBindings.KeyEscape)
                        {
                            if (nowMs - _lastEscTickMs >= 1800)
                            {
                                _lastEscTickMs = nowMs;
                                _executor.ExecuteKeyTap(spec.VirtualKey.Value, Config.BackgroundInput);
                            }
                        }
                        else
                        {
                            _executor.ExecuteKeyTap(spec.VirtualKey.Value, Config.BackgroundInput);
                        }
                    }
                    else if (spec.ClickNx.HasValue && spec.ClickNy.HasValue)
                        _executor.ExecuteClick(spec.ClickNx.Value, spec.ClickNy.Value, Config.BackgroundInput);
                }
                break;
            case "TakeoffAscend":
                _yawLearner.ResetAnchor();
                _executor.ExecuteTakeoffAndAscend(2.14, Config.BackgroundInput);
                break;
            case "Ascend":
                _executor.Ascend(Math.Max(0.1, intent.VerticalDeltaSec), Config.BackgroundInput);
                break;
            case "Descend":
                _executor.Descend(Math.Max(0.1, Math.Abs(intent.VerticalDeltaSec)), Config.BackgroundInput);
                break;
            case "Dismount":
                _yawLearner.ResetAnchor();
                _executor.Dismount(Config.BackgroundInput);
                break;
            case "SteerMove":
                var turn = intent.TurnDeltaRad ?? 0.0;
                var appliedDx = _executor.ApplySteering(turn, intent.MoveForward, AzurActionBindings.KeyW, Config.BackgroundInput, intent.Sprint, intent.VerticalDeltaSec, _yawLearner.PixelsPerDegree);
                if (appliedDx != 0 && intent.MoveForward)
                    _yawLearner.RecordMouseDx(appliedDx, nowMs);
                UpdateDeadReckoningPose(turn, intent.MoveForward, nowMs);
                break;
            case "SoftDismiss":
                _executor.StopMovement(AzurActionBindings.KeyW, Config.BackgroundInput);
                if (nowMs - _lastEscTickMs >= 1800)
                {
                    _lastEscTickMs = nowMs;
                    _executor.ExecuteKeyTap(AzurActionBindings.KeyEscape, Config.BackgroundInput);
                }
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
        if (!_hasLiveHeadingThisTick)
            _playerHeadingRad = MinimapSteering.WrapAngle(_playerHeadingRad + Math.Clamp(turnDeltaRad, -0.42, 0.42));
        if (!moveForward || nowMs - _lastVisualFixMs < 350) return;

        var stepUnits = 6.5 * SproutValleyMapProjection.BigMapPxPerMeter * dtSec;
        var nextX = _playerX + Math.Cos(_playerHeadingRad) * stepUnits;
        var nextY = _playerY + Math.Sin(_playerHeadingRad) * stepUnits;

        lock (_poseGate)
        {
            var obs = _poseTracker.Update(new PoseObservation(nextX, nextY, 0.85, nowMs));
            if (obs.Accepted)
            {
                _playerX = obs.WorldX;
                _playerY = obs.WorldZ;
                AppendLiveTrail(_playerX, _playerY);
            }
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
            if (_yawLearner.IsCalibrated && Math.Abs(_yawLearner.PixelsPerDegree - Config.YawPixelsPerDegree) >= 0.25)
            {
                try
                {
                    Config = Config with { YawPixelsPerDegree = Math.Round(_yawLearner.PixelsPerDegree, 2) };
                    AppConfigStore.Save(_configPath, Config);
                }
                catch { }
            }
            if (_activeRunId > 0)
            {
                try { ExportDiagnostics(); } catch { }
            }
            FinishCurrentHistory(outcome);
        }
    }

    public IReadOnlyList<WaypointTerrainCheck> ValidateWaypoints(IReadOnlyList<Waypoint> waypoints)
    {
        var checks = new List<WaypointTerrainCheck>(waypoints.Count);
        for (var i = 0; i < waypoints.Count; i++)
        {
            if (TerrainMap is null || !SproutValleyMapProjection.IsInGridBounds(waypoints[i].X, waypoints[i].Y))
            {
                checks.Add(new WaypointTerrainCheck(i, true, TerrainMap is null ? "Unknown" : "Unmapped"));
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

    private void AppendLiveTrail(double x, double y)
    {
        lock (_trailGate)
        {
            if (_liveTrail.Count > 0)
            {
                var last = _liveTrail[^1];
                if (double.Hypot(last.X - x, last.Y - y) < 2.0) return;
            }
            _liveTrail.Add(new Waypoint(Math.Round(x, 1), Math.Round(y, 1), "trail"));
            if (_liveTrail.Count > 600) _liveTrail.RemoveAt(0);
        }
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
        var v91Route001 = Path.Combine(ResolveAssetsRoot(), "routes", "sprout_valley_001.json");
        if (File.Exists(v91Route001))
        {
            try
            {
                var list = JsonSerializer.Deserialize<List<Waypoint>>(File.ReadAllText(v91Route001));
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
            localizationReady = _phaseLocalizer is { IsReady: true },
            localizationBackend = _localizationBackend,
            localizationResponse = Math.Round(_localizationResponse, 3),
            playerX = Math.Round(_playerX, 1),
            playerY = Math.Round(_playerY, 1),
            playerHeadingDeg = Math.Round(_playerHeadingRad * 180.0 / Math.PI, 1),
            panicHookActive = _watchdog is { HookInstalled: true } || _watchdog is { HotKeyRegistered: true },
            isElevated = IsProcessElevated,
            panicTriggerCount = System.Threading.Volatile.Read(ref _panicTriggerCount),
            liveTrail = SnapshotLiveTrail(),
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
            localizationReady = _phaseLocalizer is { IsReady: true },
            localizationBackend = _localizationBackend,
            localizationResponse = Math.Round(_localizationResponse, 3),
            playerX = Math.Round(_playerX, 1),
            playerY = Math.Round(_playerY, 1),
            playerHeadingDeg = Math.Round(_playerHeadingRad * 180.0 / Math.PI, 1),
            panicHookActive = _watchdog is { HookInstalled: true } || _watchdog is { HotKeyRegistered: true },
            isElevated = IsProcessElevated,
            panicTriggerCount = System.Threading.Volatile.Read(ref _panicTriggerCount),
            liveTrail = SnapshotLiveTrail(),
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

    private Waypoint[] SnapshotLiveTrail()
    {
        lock (_trailGate) { return _liveTrail.ToArray(); }
    }

    public void Dispose()
    {
        Stop("AppClosed");
        _phaseLocalizer?.Dispose();
    }
}
