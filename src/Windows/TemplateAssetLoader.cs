using System;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ApapNext.Core;

namespace ApapNext.Windows;

public static class TemplateAssetLoader
{
    public static int LoadDirectory(string directoryPath, TemplateCatalog catalog, string? locale = null)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
            return 0;

        var loaded = 0;
        var manifestPath = Path.Combine(directoryPath, "templates.json");
        if (!File.Exists(manifestPath))
            manifestPath = Path.Combine(directoryPath, "manifest.json");

        if (File.Exists(manifestPath))
            loaded += LoadFromManifest(manifestPath, directoryPath, catalog, TemplateCatalog.InvariantLocale);

        var targetLocale = string.IsNullOrWhiteSpace(locale) ? catalog.ActiveLocale : locale.Trim();
        if (!string.IsNullOrWhiteSpace(targetLocale))
        {
            var locDir = Path.Combine(directoryPath, targetLocale);
            var locManifest = Path.Combine(locDir, "templates.json");
            if (File.Exists(locManifest))
                loaded += LoadFromManifest(locManifest, locDir, catalog, targetLocale);
        }

        foreach (var png in Directory.EnumerateFiles(directoryPath, "*.png", SearchOption.AllDirectories))
        {
            var id = Path.GetFileNameWithoutExtension(png);
            var inferredLocale = InferLocaleFromPath(directoryPath, png) ?? TemplateCatalog.InvariantLocale;
            if (catalog.TryGet(id, out var existing, inferredLocale) &&
                string.Equals(existing.Locale, inferredLocale, StringComparison.OrdinalIgnoreCase))
                continue;

            var img = TryDecodePngToBgra(id, png);
            if (img is not null)
            {
                catalog.Register(new TemplateEntry(id, img, Locale: inferredLocale));
                loaded++;
            }
        }
        return loaded;
    }

    private static string? InferLocaleFromPath(string baseDir, string filePath)
    {
        var rel = Path.GetRelativePath(baseDir, filePath);
        var parts = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (parts.Length >= 2 && parts[0].Contains('-', StringComparison.Ordinal))
            return parts[0];
        return null;
    }

    private static int LoadFromManifest(string manifestPath, string baseDir, TemplateCatalog catalog, string defaultLocale)
    {
        var loaded = 0;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            var items = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement
                : doc.RootElement.TryGetProperty("templates", out var arr) ? arr : default;
            if (items.ValueKind != JsonValueKind.Array)
                return 0;

            foreach (var item in items.EnumerateArray())
            {
                var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                var relPath = item.TryGetProperty("file", out var fEl) ? fEl.GetString()
                            : item.TryGetProperty("path", out var pEl) ? pEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(relPath))
                    continue;

                var fullPath = Path.IsPathRooted(relPath) ? relPath : Path.Combine(baseDir, relPath);
                var img = TryDecodePngToBgra(id, fullPath);
                if (img is null) continue;

                double? rx = null, ry = null, rw = null, rh = null;
                if (item.TryGetProperty("roi", out var roiEl) && roiEl.ValueKind == JsonValueKind.Array && roiEl.GetArrayLength() == 4)
                {
                    rx = roiEl[0].GetDouble(); ry = roiEl[1].GetDouble();
                    rw = roiEl[2].GetDouble(); rh = roiEl[3].GetDouble();
                }

                var threshold = item.TryGetProperty("threshold", out var thEl) ? thEl.GetDouble() : 0.85;
                var screen = item.TryGetProperty("screen", out var scEl) ? scEl.GetString() : null;
                var locale = item.TryGetProperty("locale", out var locEl) && !string.IsNullOrWhiteSpace(locEl.GetString())
                    ? locEl.GetString()! : defaultLocale;

                catalog.Register(new TemplateEntry(id, img, rx, ry, rw, rh, threshold, screen, locale));
                loaded++;
            }
        }
        catch { }
        return loaded;
    }

    public static TemplateImage? TryDecodePngToBgra(string id, string filePath)
    {
        if (!File.Exists(filePath)) return null;
        try
        {
            using var fs = File.OpenRead(filePath);
            var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) return null;
            var frame = decoder.Frames[0];
            BitmapSource bgra = frame.Format == PixelFormats.Bgra32
                ? frame : new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            var w = bgra.PixelWidth; var h = bgra.PixelHeight; var stride = w * 4;
            var pixels = new byte[h * stride];
            bgra.CopyPixels(pixels, stride, 0);
            return new TemplateImage(id, w, h, pixels);
        }
        catch { return null; }
    }
}
