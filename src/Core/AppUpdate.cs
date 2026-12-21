using System.Text.Json;

namespace Apap.Core;

public sealed record AppRelease(string Version, string Published, string Notes, long Size, string Digest, string Tag, bool Preview = false)
{
    public string FileName => $"APAP-NEXT-{Version}-win-x64.zip";
    public string Url => $"{AppUpdate.Repository}/releases/download/{Tag}/{FileName}";
}

public sealed partial class AppUpdate
{
    public const string Repository = "https://github.com/xeKapw/APAP-NEXT";
    private static readonly string[] PreviewPrefixes = ["alpha-v", "beta-v", "rc-v"];
    private static readonly HttpClient Client = new()
    {
        DefaultRequestHeaders = { { "User-Agent", "APAP-NEXT" } },
        MaxResponseContentBufferSize = 4 * 1024 * 1024
    };
    private readonly object _gate = new();
    private AppRelease? _release;
    private CancellationTokenSource? _download;
    private long _bytes;
    private string _state = "idle";
    private string? _zip;
    private readonly string? _previewFile;
    private bool _allowPreview;

    public AppUpdate() { }

    public AppUpdate(string root)
    {
        _previewFile = Path.Combine(root, "allow-preview-updates.flag");
        _allowPreview = File.Exists(_previewFile);
    }

    public void SetPreview(bool enabled)
    {
        lock (_gate)
        {
            if (_state is "checking" or "downloading" or "installing") throw new DataError("update.busy");
            if (_allowPreview == enabled) return;
            if (_previewFile != null)
            {
                if (enabled) JsonFile.Save(_previewFile, true);
                else File.Delete(_previewFile);
            }
            _allowPreview = enabled;
            _release = null;
            _zip = null;
            _state = "idle";
        }
    }

    public object Status()
    {
        lock (_gate) return new { State = _state, AllowPreview = _allowPreview, Release = _release, Bytes = Interlocked.Read(ref _bytes),
            Sources, Source = _source, LatencyMs = _latency, BytesPerSecond = _speed, Switches = _switches };
    }

    public static AppRelease? SelectRelease(JsonElement releases, Version current, bool allowPreview = false)
    {
        AppRelease? best = null;
        var highest = current;
        foreach (var item in releases.EnumerateArray())
        {
            if (item.GetProperty("draft").GetBoolean()) continue;
            if (!item.TryGetProperty("tag_name", out var tagName) || tagName.GetString() is not string tag) continue;
            var prefix = PreviewPrefixes.FirstOrDefault(p => tag.StartsWith(p, StringComparison.OrdinalIgnoreCase));
            bool preview = prefix != null || item.GetProperty("prerelease").GetBoolean();
            if (preview && !allowPreview) continue;
            var text = prefix != null ? tag[prefix.Length..] : tag.StartsWith('v') ? tag[1..] : tag;
            if (!Version.TryParse(text, out var version) || version.Build < 0 || version.ToString(3) != text || version <= current) continue;
            if (version < highest || (version == highest && (preview || best?.Preview != true))) continue;
            var name = $"APAP-NEXT-{text}-win-x64.zip";
            var assets = item.GetProperty("assets");
            var zip = assets.EnumerateArray().FirstOrDefault(a => a.GetProperty("name").GetString() == name);
            if (zip.ValueKind == JsonValueKind.Undefined || zip.GetProperty("size").GetInt64() <= 0) continue;
            var digest = zip.TryGetProperty("digest", out var hash) ? hash.GetString() : null;
            var sha = digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true ? digest[7..] : "";
            if (sha == "" && !assets.EnumerateArray().Any(a => a.GetProperty("name").GetString() == name + ".sha256")) continue;
            best = new(text, item.GetProperty("published_at").GetString() ?? "", item.GetProperty("body").GetString() ?? "",
                zip.GetProperty("size").GetInt64(), sha, tag, preview);
            highest = version;
        }
        return best;
    }

    public async Task CheckAsync(Version current, CancellationToken cancel)
    {
        lock (_gate)
        {
            if (_state is "checking" or "downloading" or "installing") throw new DataError("update.busy");
            _state = "checking";
        }
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var json = await Client.GetByteArrayAsync("https://api.github.com/repos/xeKapw/APAP-NEXT/releases?per_page=30", timeout.Token);
            using var doc = JsonDocument.Parse(json);
            var latest = SelectRelease(doc.RootElement, current, _allowPreview);
            lock (_gate)
            {
                _release = latest;
                _zip = null;
                _state = latest == null ? "current" : "available";
            }
        }
        catch (Exception ex)
        {
            lock (_gate) _state = _zip != null ? "ready" : _release != null ? "available" : "idle";
            if (ex is DataError) throw;
            throw new DataError("update.checkFailed", ex);
        }
    }

    public void Cancel()
    {
        lock (_gate) _download?.Cancel();
    }

    public async Task DownloadAsync(string root, CancellationToken cancel, string source = "auto")
    {
        source = CheckedSource(source);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        AppRelease release;
        lock (_gate)
        {
            if (_state != "available" || _release == null) throw new DataError("update.busy");
            release = _release;
            _download = stop;
            _bytes = 0;
            _source = null;
            _latency = null;
            _speed = _switches = 0;
            _state = "downloading";
        }
        var zip = Path.Combine(root, "downloads", release.FileName);
        var part = zip + ".part";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(zip)!);
            var token = stop.Token;
            var digest = release.Digest;
            if (digest == "")
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                var sidecar = await Client.GetStringAsync(release.Url + ".sha256", timeout.Token);
                digest = sidecar.Trim().Split(' ')[0];
            }
            if (digest.Length != 64 || !digest.All(Uri.IsHexDigit)) throw new DataError("update.hashMissing");
            await TransferAsync(release with { Digest = digest }, source, part, token);
            token.ThrowIfCancellationRequested();
            File.Move(part, zip, true);
            lock (_gate)
            {
                _release = release with { Digest = digest };
                _zip = zip;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            throw new DataError("update.hashMissing", ex);
        }
        finally
        {
            try { if (_zip == null && Directory.Exists(Path.GetDirectoryName(part))) File.Delete(part); }
            finally
            {
                lock (_gate)
                {
                    _download = null;
                    _state = _zip == null ? "available" : "ready";
                }
            }
        }
    }

    public void Install(Action<string, AppRelease> install)
    {
        lock (_gate)
        {
            if (_state != "ready" || _zip == null || _release == null) throw new DataError("update.busy");
            _state = "installing";
        }
        try { install(_zip, _release); }
        catch
        {
            lock (_gate) _state = "ready";
            throw;
        }
    }
}
