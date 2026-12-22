using Apap.Games.AzurPromilia;
using Apap.Plugins.JapaneseClient;
using Apap.Windows;

namespace Apap.Desktop;

internal sealed partial class Workbench
{
    private bool IsJapanese => _settings.GameLocale == JapaneseClient.Locale;
    internal static bool JapaneseEnabled(string root) => File.Exists(Path.Combine(root, "japanese-client.flag"));
    internal static string ProfileFile(string root, bool japanese, string file) =>
        japanese ? Path.Combine(root, JapaneseClient.Locale, file) : Path.Combine(root, file);

    private static Settings ReadProfile(string path, bool japanese)
    {
        var profile = ReadSettings(JsonFile.Read<Settings>(path));
        if ((profile.GameLocale == JapaneseClient.Locale) != japanese) throw new DataError("settings.locale");
        return profile;
    }

    private Dictionary<string, string> ReadJapaneseNames() => JsonFile.Read<Dictionary<string, string>>(
        Path.Combine(_content, "games", GameLibrary.GameId, "visual", JapaneseClient.Locale, "boss-names.json"));

    private void SwitchJapanese(bool enabled)
    {
        if (enabled == IsJapanese) return;
        string PathFor(string name) => ProfileFile(_root, enabled, name);
        var file = PathFor("settings.json");
        var next = File.Exists(file) ? ReadProfile(file, enabled) :
            ReadSettings(enabled ? JapaneseClient.Defaults(_settings) : Settings.Defaults());
        // Both clients share the journal. A stale Japanese profile must never shorten retention.
        if (enabled) next = next with { PatrolRetentionDays = _settings.PatrolRetentionDays };
        if (_overlayOptions.Enabled) GameDevice.CheckShortcuts([_overlayOptions.CaptureKey, _overlayOptions.CycleTargetKey], next.Device.StopKey);
        var library = new GameLibrary(_root, _content, Build, next.GameLocale, _log, ValidateJob);
        if (enabled && (!library.OcrModelAvailable() || ReadJapaneseNames().Count == 0)) throw new DataError("jp.resources");
        T? Read<T>(string name) where T : class => File.Exists(PathFor(name)) ? JsonFile.Read<T>(PathFor(name)) : null;
        var turn = new TurnCalibration(next.TurnProfile(), Read<TurnEstimate>("turn-calibration.json"));
        var speed = Read<FlightEstimate>("flight-speed.json");
        var flight = new FlightSpeed(speed);
        string flag = Path.Combine(_root, "japanese-client.flag");
        lock (_turnSave)
        {
            SaveTurn(true);
            if (enabled)
            {
                JsonFile.Save(file, next);
                File.WriteAllText(flag, JapaneseClient.Version);
            }
            else File.Delete(flag);
            _settings = next;
            _library = library;
            _turn = turn;
            _savedTurn = turn.Estimate;
            _flightSpeed = flight;
            _savedFlight = speed;
        }
        lock (_control)
        {
            _intent++;
            _hatchAlarm.Cancel();
            _chosenExe = null;
            _exploration = null;
            BindIdle();
        }
        _processTuning.Configure(next.Device, next.ExcludeFirstCore, next.GamePriority);
        _log.Add("settings.saved", next.GameLocale);
    }
}
