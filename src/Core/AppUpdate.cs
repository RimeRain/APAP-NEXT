using System.Security.Cryptography;
using System.Text.Json;

namespace Apap.Core;

public sealed record AppRelease(string Version, string Published, string Notes, long Size, string Digest, string Tag)
{
    public string FileName => $"APAP-NEXT-{Version}-win-x64.zip";
    public string Url => $"{AppUpdate.Repository}/releases/download/{Tag}/{FileName}";
}

public sealed class AppUpdate
{
    public const string Repository = "https://github.com/xeKapw/APAP-NEXT";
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

    public object Status()
    {
        lock (_gate) return new { State = _state, Release = _release, Bytes = Interlocked.Read(ref _bytes) };
    }

    public static AppRelease? SelectRelease(JsonElement releases, Version current)
    {
        AppRelease? best = null;
        foreach (var item in releases.EnumerateArray())
        {
            if (item.GetProperty("draft").GetBoolean() || item.GetProperty("prerelease").GetBoolean()) continue;
            var tag = item.GetProperty("tag_name").GetString() ?? "";
            var text = tag.StartsWith('v') ? tag[1..] : tag;
            if (!Version.TryParse(text, out var version) || version.Build < 0 || version.ToString(3) != text || version <= current) continue;
            var name = $"APAP-NEXT-{text}-win-x64.zip";
            var assets = item.GetProperty("assets");
            var zip = assets.EnumerateArray().FirstOrDefault(a => a.GetProperty("name").GetString() == name);
            if (zip.ValueKind == JsonValueKind.Undefined) continue;
            var digest = zip.TryGetProperty("digest", out var hash) ? hash.GetString() : null;
            var sha = digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true ? digest[7..] : "";
            if (sha == "" && !assets.EnumerateArray().Any(a => a.GetProperty("name").GetString() == name + ".sha256")) continue;
            best = new(text, item.GetProperty("published_at").GetString() ?? "", item.GetProperty("body").GetString() ?? "",
                zip.GetProperty("size").GetInt64(), sha, tag);
            current = version;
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
            var latest = SelectRelease(doc.RootElement, current);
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

    public async Task DownloadAsync(string root, CancellationToken cancel)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        AppRelease release;
        lock (_gate)
        {
            if (_state != "available" || _release == null) throw new DataError("update.busy");
            release = _release;
            _download = stop;
            _bytes = 0;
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
                var sidecar = await Client.GetStringAsync(release.Url + ".sha256", token);
                digest = sidecar.Trim().Split(' ')[0];
            }
            if (digest.Length != 64 || !digest.All(Uri.IsHexDigit)) throw new DataError("update.hashMissing");
            using var response = await Client.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(token);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = File.Create(part))
            {
                var buffer = new byte[131072];
                int count;
                while ((count = await input.ReadAsync(buffer, token)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, count), token);
                    hash.AppendData(buffer, 0, count);
                    Interlocked.Add(ref _bytes, count);
                }
            }
            if (_bytes != release.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(digest, StringComparison.OrdinalIgnoreCase))
                throw new DataError("update.invalid");
            token.ThrowIfCancellationRequested();
            File.Move(part, zip, true);
            lock (_gate)
            {
                _release = release with { Digest = digest };
                _zip = zip;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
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
