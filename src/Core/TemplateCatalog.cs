using System;
using System.Collections.Generic;

namespace ApapNext.Core;

public sealed record TemplateEntry(
    string Id,
    TemplateImage Image,
    double? RoiX = null,
    double? RoiY = null,
    double? RoiW = null,
    double? RoiH = null,
    double Threshold = 0.85,
    string? ScreenId = null,
    string Locale = "*");

public sealed class TemplateCatalog
{
    public const string DefaultLocale = "zh-CN";
    public const string InvariantLocale = "*";

    private readonly Dictionary<string, Dictionary<string, TemplateEntry>> _entries =
        new(StringComparer.OrdinalIgnoreCase);

    public string ActiveLocale { get; set; } = DefaultLocale;

    public int Count
    {
        get
        {
            var total = 0;
            foreach (var byLocale in _entries.Values)
                total += byLocale.Count;
            return total;
        }
    }

    public void Register(TemplateEntry entry)
    {
        var locale = string.IsNullOrWhiteSpace(entry.Locale) ? InvariantLocale : entry.Locale.Trim();
        if (!_entries.TryGetValue(entry.Id, out var byLocale))
        {
            byLocale = new Dictionary<string, TemplateEntry>(StringComparer.OrdinalIgnoreCase);
            _entries[entry.Id] = byLocale;
        }
        byLocale[locale] = entry with { Locale = locale };
    }

    public bool TryGet(string templateId, out TemplateEntry entry, string? locale = null)
    {
        if (_entries.TryGetValue(templateId, out var byLocale))
        {
            var target = string.IsNullOrWhiteSpace(locale) ? ActiveLocale : locale.Trim();
            if (byLocale.TryGetValue(target, out entry!))
                return true;
            if (byLocale.TryGetValue(InvariantLocale, out entry!))
                return true;
            if (!string.Equals(target, DefaultLocale, StringComparison.OrdinalIgnoreCase) &&
                byLocale.TryGetValue(DefaultLocale, out entry!))
                return true;
            foreach (var any in byLocale.Values)
            {
                entry = any;
                return true;
            }
        }

        entry = null!;
        return false;
    }

    public TemplateMatchResult Match(
        string templateId,
        FramePacket frame,
        double? thresholdOverride = null,
        string? locale = null)
    {
        if (!TryGet(templateId, out var entry, locale))
            return new TemplateMatchResult(false, 0.0, new PixelPoint(0, 0), new PixelRect(0, 0, 0, 0));

        PixelRect? roi = null;
        if (entry.RoiX.HasValue && entry.RoiY.HasValue && entry.RoiW.HasValue && entry.RoiH.HasValue)
        {
            roi = CoordinateMap.NormalizedRoiToClient(
                entry.RoiX.Value, entry.RoiY.Value, entry.RoiW.Value, entry.RoiH.Value,
                frame.Width, frame.Height);
        }

        return (frame.Width >= 64 && frame.Height >= 64) ? OpenCvVision.MatchTemplate(frame, entry.Image, roi, threshold: thresholdOverride ?? entry.Threshold) : TemplateMatcher.FindBestMatch(
            frame,
            entry.Image,
            roi,
            threshold: thresholdOverride ?? entry.Threshold);
    }
}

