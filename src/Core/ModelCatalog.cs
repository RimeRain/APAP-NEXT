using System.Security.Cryptography;
using System.Text.Json;

namespace Apap.Core;

public enum ModelVerificationStatus
{
    Verified,
    Missing,
    HashMismatch,
    SizeMismatch,
    InvalidPath
}

public sealed record ModelEntry(
    string Id,
    string RelativePath,
    string Sha256,
    long SizeBytes,
    string Precision = "fp32",
    int BaselineHeight = 1080,
    bool Optional = true);

public sealed record ModelManifest(int Schema, ModelEntry[] Models);

public readonly record struct ScaledRoi(int X, int Y, int Width, int Height);

// External ONNX model manifest validator (path traversal, extension, size, SHA-256) and 1080p proportional scaler.
// Large or optional models are never bundled into source; missing or tampered entries degrade gracefully.
public static class ModelCatalog
{
    private const long MaxModelBytes = 512L * 1024 * 1024;

    public static bool ValidModelPath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || relativePath.Length > 200) return false;
        if (relativePath.Contains('\\') || relativePath.StartsWith('/')) return false;
        string[] segments = relativePath.Split('/');
        if (segments.Length == 0 || !segments.All(PackFiles.ValidName)) return false;
        return relativePath.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryParseJson(string json, out ModelManifest? manifest, out string? error)
    {
        manifest = null;
        error = null;
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException)
        {
            error = "model.invalidJson";
            return false;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "model.invalidJson";
                return false;
            }
            if (!root.TryGetProperty("schema", out var schemaProp) ||
                schemaProp.ValueKind != JsonValueKind.Number ||
                !schemaProp.TryGetInt32(out int schema) || schema != 1)
            {
                error = "model.unsupportedSchema";
                return false;
            }
            if (!root.TryGetProperty("models", out var modelsProp) || modelsProp.ValueKind != JsonValueKind.Array)
            {
                error = "model.missingEntries";
                return false;
            }

            List<ModelEntry> entries = [];
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in modelsProp.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    error = "model.invalidEntry";
                    return false;
                }
                string id = ReadString(item, "id");
                string path = ReadString(item, "path");
                string sha = ReadString(item, "sha256");
                if (string.IsNullOrWhiteSpace(id) || !PackFiles.ValidName(id))
                {
                    error = "model.invalidId";
                    return false;
                }
                if (!ValidModelPath(path) || !seenPaths.Add(path))
                {
                    error = "model.invalidPath";
                    return false;
                }
                if (!PackFiles.IsHash(sha))
                {
                    error = "model.invalidHash";
                    return false;
                }
                if (!item.TryGetProperty("size_bytes", out var sizeProp) ||
                    sizeProp.ValueKind != JsonValueKind.Number ||
                    !sizeProp.TryGetInt64(out long sizeBytes) ||
                    sizeBytes <= 0 || sizeBytes > MaxModelBytes)
                {
                    error = "model.invalidSize";
                    return false;
                }

                string precision = ReadString(item, "precision");
                if (string.IsNullOrEmpty(precision)) precision = "fp32";
                precision = precision.ToLowerInvariant();
                if (precision is not ("fp32" or "fp16" or "int8"))
                {
                    error = "model.invalidPrecision";
                    return false;
                }

                int baseline = item.TryGetProperty("baseline_height", out var bhProp) &&
                               bhProp.ValueKind == JsonValueKind.Number &&
                               bhProp.TryGetInt32(out int bh) && bh > 0 ? bh : 1080;
                bool optional = !item.TryGetProperty("optional", out var optProp) ||
                                optProp.ValueKind != JsonValueKind.False;

                entries.Add(new ModelEntry(id, path, sha.ToLowerInvariant(), sizeBytes, precision, baseline, optional));
            }

            manifest = new ModelManifest(schema, [.. entries]);
            return true;
        }
    }

    public static bool TryLoadManifest(string directory, out ModelManifest? manifest)
    {
        manifest = null;
        if (string.IsNullOrWhiteSpace(directory)) return false;
        string path = Path.Combine(directory, "manifest.json");
        if (!File.Exists(path)) return false;
        try { return TryParseJson(File.ReadAllText(path), out manifest, out _); }
        catch (IOException) { return false; }
    }

    public static ModelVerificationStatus VerifyBytes(ReadOnlySpan<byte> payload, ModelEntry entry)
    {
        if (entry == null || !ValidModelPath(entry.RelativePath))
            return ModelVerificationStatus.InvalidPath;
        if (payload.Length != entry.SizeBytes)
            return ModelVerificationStatus.SizeMismatch;
        string actual = Convert.ToHexStringLower(SHA256.HashData(payload));
        return string.Equals(actual, entry.Sha256, StringComparison.OrdinalIgnoreCase)
            ? ModelVerificationStatus.Verified
            : ModelVerificationStatus.HashMismatch;
    }

    public static ModelVerificationStatus VerifyEntry(string modelRoot, ModelEntry entry, out string? fullPath)
    {
        fullPath = null;
        if (string.IsNullOrWhiteSpace(modelRoot) || entry == null || !ValidModelPath(entry.RelativePath))
            return ModelVerificationStatus.InvalidPath;

        string rootFull = Path.GetFullPath(modelRoot);
        string candidate = Path.GetFullPath(Path.Combine(rootFull, entry.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!candidate.StartsWith(rootFull.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase))
            return ModelVerificationStatus.InvalidPath;

        if (!File.Exists(candidate)) return ModelVerificationStatus.Missing;
        if ((File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0)
            return ModelVerificationStatus.InvalidPath;

        var info = new FileInfo(candidate);
        if (info.Length != entry.SizeBytes) return ModelVerificationStatus.SizeMismatch;
        if (!string.Equals(PackFiles.Digest(candidate), entry.Sha256, StringComparison.OrdinalIgnoreCase))
            return ModelVerificationStatus.HashMismatch;

        fullPath = candidate;
        return ModelVerificationStatus.Verified;
    }

    // If a manifest is present in modelRoot and lists this file, enforce strict size + SHA-256 verification.
    // If no manifest is present (unmanaged local drop-in), allow existing non-symlink .onnx files.
    public static ModelVerificationStatus VerifyFile(string modelRoot, string relativePath, ModelManifest? manifest, out string? fullPath)
    {
        fullPath = null;
        if (!ValidModelPath(relativePath)) return ModelVerificationStatus.InvalidPath;
        if (manifest != null)
        {
            var entry = manifest.Models.FirstOrDefault(m =>
                string.Equals(m.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase));
            if (entry != null) return VerifyEntry(modelRoot, entry, out fullPath);
        }

        string rootFull = Path.GetFullPath(modelRoot);
        string candidate = Path.GetFullPath(Path.Combine(rootFull, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!candidate.StartsWith(rootFull.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase))
            return ModelVerificationStatus.InvalidPath;
        if (!File.Exists(candidate)) return ModelVerificationStatus.Missing;
        if ((File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0)
            return ModelVerificationStatus.InvalidPath;
        fullPath = candidate;
        return ModelVerificationStatus.Verified;
    }

    public static double ScaleFrom1080p(int frameHeight) =>
        frameHeight > 0 ? frameHeight / 1080.0 : 1.0;

    public static ScaledRoi ScaleRoiFrom1080p(
        int baseX, int baseY, int baseW, int baseH,
        int frameWidth, int frameHeight,
        bool rightAnchored = false)
    {
        double scale = ScaleFrom1080p(frameHeight);
        int w = Math.Max(1, (int)Math.Round(baseW * scale));
        int h = Math.Max(1, (int)Math.Round(baseH * scale));
        int x = rightAnchored
            ? frameWidth - (int)Math.Round((1920 - baseX) * scale)
            : (int)Math.Round(baseX * scale);
        int y = (int)Math.Round(baseY * scale);
        x = Math.Clamp(x, 0, Math.Max(0, frameWidth - 1));
        y = Math.Clamp(y, 0, Math.Max(0, frameHeight - 1));
        w = Math.Clamp(w, 1, Math.Max(1, frameWidth - x));
        h = Math.Clamp(h, 1, Math.Max(1, frameHeight - y));
        return new ScaledRoi(x, y, w, h);
    }

    private static string ReadString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? (prop.GetString() ?? "").Trim() : "";
}
