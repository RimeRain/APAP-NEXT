using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ApapNext.Core;

public sealed record WorkshopManifest(
    string Id,
    string Name,
    string Version,
    string Author,
    string ContentType,
    string GameId,
    string MinHostVersion,
    string MapId);

public sealed record WorkshopPackInfo(
    string Id,
    string Name,
    string Version,
    string Source,
    string Digest,
    bool HasLocalOverride);

public sealed record WorkshopOperationResult(bool Ok, string Message, string? PackId = null);

public sealed class WorkshopCatalog
{
    private static readonly HashSet<string> ForbiddenExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".dll", ".exe", ".ps1", ".bat", ".cmd", ".vbs", ".js", ".msi", ".scr", ".com", ".sys"
    };

    private readonly string _builtinDir;
    private readonly string _subscribedDir;
    private readonly string _overridesDir;
    private readonly Version _hostVersion;

    public WorkshopCatalog(string builtinDir, string dataWorkshopDir, string hostVersion = "0.1.0")
    {
        _builtinDir = builtinDir;
        _subscribedDir = Path.Combine(dataWorkshopDir, "subscribed");
        _overridesDir = Path.Combine(dataWorkshopDir, "overrides");
        _hostVersion = Version.TryParse(hostVersion, out var v) ? v : new Version(0, 1, 0);
    }

    public static bool IsSafeRelativePath(string entryName)
    {
        if (string.IsNullOrWhiteSpace(entryName))
            return false;
        var normalized = entryName.Replace('\\', '/').TrimStart('/');
        if (normalized.Contains("..", StringComparison.Ordinal))
            return false;
        var ext = Path.GetExtension(normalized);
        return string.IsNullOrEmpty(ext) || !ForbiddenExtensions.Contains(ext);
    }

    public bool IsCompatible(WorkshopManifest manifest)
    {
        if (string.IsNullOrWhiteSpace(manifest.Id) || string.IsNullOrWhiteSpace(manifest.Name))
            return false;
        if (Version.TryParse(manifest.MinHostVersion, out var minVer) && _hostVersion < minVer)
            return false;
        return true;
    }

    public static string ComputeFileSha256(string filePath)
    {
        using var sha = SHA256.Create();
        using var fs = File.OpenRead(filePath);
        var hash = sha.ComputeHash(fs);
        return "sha256:" + Convert.ToHexString(hash).ToLowerInvariant()[..16];
    }

    public IReadOnlyList<WorkshopPackInfo> ListPacks()
    {
        var map = new Dictionary<string, WorkshopPackInfo>(StringComparer.OrdinalIgnoreCase);
        ScanRoot(_builtinDir, "BuiltIn", map);
        ScanRoot(_subscribedDir, "Subscribed", map);

        if (Directory.Exists(_overridesDir))
        {
            foreach (var dir in Directory.EnumerateDirectories(_overridesDir))
            {
                var id = Path.GetFileName(dir);
                if (map.TryGetValue(id, out var existing))
                {
                    map[id] = existing with { HasLocalOverride = true };
                }
                else
                {
                    var m = TryReadManifest(Path.Combine(dir, "manifest.json"));
                    if (m is not null)
                    {
                        map[id] = new WorkshopPackInfo(
                            m.Id, m.Name, m.Version, "LocalOverride",
                            ComputeFileSha256(Path.Combine(dir, "manifest.json")), true);
                    }
                }
            }
        }

        return map.Values.OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public WorkshopOperationResult ImportZip(string zipPath)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            return new WorkshopOperationResult(false, "ZIP file not found");

        using var archive = ZipFile.OpenRead(zipPath);
        ZipArchiveEntry? manifestEntry = null;
        foreach (var entry in archive.Entries)
        {
            if (!IsSafeRelativePath(entry.FullName))
                return new WorkshopOperationResult(false, $"Blocked unsafe entry: {entry.FullName}");
            if (string.Equals(Path.GetFileName(entry.FullName), "manifest.json", StringComparison.OrdinalIgnoreCase) &&
                entry.FullName.Count(c => c == '/' || c == '\\') <= 1)
            {
                manifestEntry = entry;
            }
        }

        if (manifestEntry is null)
            return new WorkshopOperationResult(false, "Missing manifest.json");

        WorkshopManifest? manifest;
        using (var ms = new MemoryStream())
        {
            using (var s = manifestEntry.Open()) s.CopyTo(ms);
            manifest = TryReadManifestJson(Encoding.UTF8.GetString(ms.ToArray()));
        }

        if (manifest is null || !IsSafePackId(manifest.Id) || !IsCompatible(manifest))
            return new WorkshopOperationResult(false, "Incompatible or invalid manifest");

        var targetDir = Path.Combine(_subscribedDir, SanitizeId(manifest.Id));
        if (Directory.Exists(targetDir))
            Directory.Delete(targetDir, recursive: true);
        Directory.CreateDirectory(targetDir);

        var prefix = manifestEntry.FullName.Contains('/') || manifestEntry.FullName.Contains('\\')
            ? Path.GetDirectoryName(manifestEntry.FullName)!.Replace('\\', '/') + "/"
            : string.Empty;

        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
                continue;
            var rel = entry.FullName.Replace('\\', '/');
            if (!string.IsNullOrEmpty(prefix) && rel.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                rel = rel[prefix.Length..];
            var outPath = Path.GetFullPath(Path.Combine(targetDir, rel));
            if (!IsSubPathOf(targetDir, outPath))
                continue;
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            entry.ExtractToFile(outPath, overwrite: true);
        }

        return new WorkshopOperationResult(true, "Imported", manifest.Id);
    }

    public WorkshopOperationResult CreateLocalOverride(string packId)
    {
        if (!IsSafePackId(packId)) return new WorkshopOperationResult(false, "Invalid pack id", packId);
        var srcDir = ResolvePackDirectory(packId, preferOverride: false);
        if (srcDir is null)
            return new WorkshopOperationResult(false, "Pack not found", packId);

        var dstDir = Path.Combine(_overridesDir, SanitizeId(packId));
        CopyDirectory(srcDir, dstDir);
        return new WorkshopOperationResult(true, "Override created", packId);
    }

    public WorkshopOperationResult RevertLocalOverride(string packId)
    {
        var dstDir = Path.Combine(_overridesDir, SanitizeId(packId));
        if (Directory.Exists(dstDir))
            Directory.Delete(dstDir, recursive: true);
        return new WorkshopOperationResult(true, "Override reverted", packId);
    }

    public WorkshopOperationResult ExportZip(string packId, string outputZipPath)
    {
        var srcDir = ResolvePackDirectory(packId, preferOverride: true);
        if (srcDir is null)
            return new WorkshopOperationResult(false, "Pack not found", packId);

        var outDir = Path.GetDirectoryName(outputZipPath);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);
        if (File.Exists(outputZipPath))
            File.Delete(outputZipPath);

        ZipFile.CreateFromDirectory(srcDir, outputZipPath, CompressionLevel.Optimal, includeBaseDirectory: false);
        return new WorkshopOperationResult(true, "Exported", packId);
    }


    public bool TryLoadPackRoute(string packId, out List<Waypoint> waypoints)
    {
        waypoints = new List<Waypoint>();
        if (!IsSafePackId(packId))
            return false;

        var dir = ResolvePackDirectory(packId, preferOverride: true);
        if (dir is null)
            return false;

        string[] candidates =
        {
            Path.Combine(dir, "route.json"),
            Path.Combine(dir, "routes", "sprout_valley.json")
        };

        foreach (var path in candidates)
        {
            if (!IsSubPathOf(dir, path) || !File.Exists(path))
                continue;
            try
            {
                var parsed = JsonSerializer.Deserialize<List<Waypoint>>(File.ReadAllText(path));
                if (parsed is { Count: > 0 })
                {
                    waypoints = parsed;
                    return true;
                }
            }
            catch { }
        }
        return false;
    }

    private string? ResolvePackDirectory(string packId, bool preferOverride)
    {
        var safe = SanitizeId(packId);
        if (preferOverride)
        {
            var ov = Path.Combine(_overridesDir, safe);
            if (Directory.Exists(ov)) return ov;
        }
        var sub = Path.Combine(_subscribedDir, safe);
        if (Directory.Exists(sub)) return sub;

        if (Directory.Exists(_builtinDir))
        {
            foreach (var dir in Directory.EnumerateDirectories(_builtinDir))
            {
                var m = TryReadManifest(Path.Combine(dir, "manifest.json"));
                if (m is not null && string.Equals(m.Id, packId, StringComparison.OrdinalIgnoreCase))
                    return dir;
            }
        }
        return null;
    }

    private static void ScanRoot(string rootDir, string source, Dictionary<string, WorkshopPackInfo> map)
    {
        if (!Directory.Exists(rootDir))
            return;
        foreach (var dir in Directory.EnumerateDirectories(rootDir))
        {
            var manifestPath = Path.Combine(dir, "manifest.json");
            var m = TryReadManifest(manifestPath);
            if (m is null) continue;
            map[m.Id] = new WorkshopPackInfo(
                m.Id, m.Name, m.Version, source, ComputeFileSha256(manifestPath), false);
        }
    }

    private static WorkshopManifest? TryReadManifest(string path) =>
        File.Exists(path) ? TryReadManifestJson(File.ReadAllText(path)) : null;

    public static WorkshopManifest? TryReadManifestJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var id = r.TryGetProperty("id", out var i) ? i.GetString() : null;
            var name = r.TryGetProperty("name", out var n) ? n.GetString() : null;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
                return null;
            return new WorkshopManifest(
                id,
                name,
                r.TryGetProperty("version", out var v) ? v.GetString() ?? "0.1.0" : "0.1.0",
                r.TryGetProperty("author", out var a) ? a.GetString() ?? "" : "",
                r.TryGetProperty("contentType", out var c) ? c.GetString() ?? "route" : "route",
                r.TryGetProperty("gameId", out var g) ? g.GetString() ?? "AzurPromilia" : "AzurPromilia",
                r.TryGetProperty("minHostVersion", out var mh) ? mh.GetString() ?? "0.1.0" : "0.1.0",
                r.TryGetProperty("mapId", out var mp) ? mp.GetString() ?? "sprout_valley" : "sprout_valley");
        }
        catch
        {
            return null;
        }
    }

    public static bool IsSafePackId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id is "." or ".." || id.Contains("..", StringComparison.Ordinal))
            return false;
        foreach (var ch in id)
        {
            var ok = (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') ||
                     (ch >= '0' && ch <= '9') || ch is '.' or '_' or '-';
            if (!ok) return false;
        }
        return true;
    }

    public static bool IsSubPathOf(string baseDir, string candidatePath)
    {
        var fullBase = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                       + Path.DirectorySeparatorChar;
        var fullCandidate = Path.GetFullPath(candidatePath);
        return fullCandidate.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase);
    }

    private static string SanitizeId(string id)
    {
        if (!IsSafePackId(id)) throw new ArgumentException("Invalid pack id", nameof(id));
        return id;
    }

    private static void CopyDirectory(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(src, file);
            var target = Path.Combine(dst, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }
}
