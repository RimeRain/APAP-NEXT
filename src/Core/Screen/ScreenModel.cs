using System.Text.Json;
using System.Text.Json.Serialization;

namespace APAPNext.Core.Screen;

public readonly record struct ScreenArea(double X, double Y, double Width, double Height)
{
    public bool Valid => X >= 0 && Y >= 0 && Width > 0 && Height > 0 && X + Width <= 1 && Y + Height <= 1;

    public bool Intersects(ScreenArea other) => X < other.X + other.Width && other.X < X + Width
        && Y < other.Y + other.Height && other.Y < Y + Height;
}

public sealed record ScreenFeature(ScreenArea Area, string? Template = null, string[]? Include = null,
    string[]? Exclude = null, bool RequireHighlight = false)
{
    public bool MatchesText(string text, bool highlighted) => (!RequireHighlight || highlighted)
        && Include?.Any(word => text.Contains(word, StringComparison.OrdinalIgnoreCase)) == true
        && Exclude?.Any(word => text.Contains(word, StringComparison.OrdinalIgnoreCase)) != true;
}

[JsonConverter(typeof(JsonStringEnumConverter<ScreenLayer>))]
public enum ScreenLayer { BasePage, Overlay, Transition, Unknown }

public sealed record PageRule(ScreenLayer Layer, string[] Required, string[]? Excluded = null,
    Dictionary<string, ScreenArea>? Interactions = null, int Priority = 0);

public sealed record ScreenState(string? BasePage, string? Overlay = null, bool Transition = false,
    bool UnknownOverlay = false)
{
    public ScreenLayer Top => Transition ? ScreenLayer.Transition : UnknownOverlay ? ScreenLayer.Unknown
        : Overlay != null ? ScreenLayer.Overlay : BasePage != null ? ScreenLayer.BasePage : ScreenLayer.Unknown;
}

public sealed class ScreenModel
{
    public Dictionary<string, PageRule> Pages { get; init; } = [];
    public Dictionary<string, ScreenFeature> Features { get; init; } = [];
    public string[] DangerWords { get; init; } = [];

    // Each ID is replaced as a unit. Missing files and template images fall back to common.
    public static ScreenModel Load(string templatesRoot, string locale)
    {
        if (string.IsNullOrWhiteSpace(locale) || locale.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
            throw new ArgumentException("Invalid locale", nameof(locale));
        var common = Path.Combine(templatesRoot, "common");
        var local = Path.Combine(templatesRoot, locale);
        var model = new ScreenModel();
        var danger = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in new[] { common, local })
        {
            var file = Path.Combine(directory, "screens.json");
            if (!File.Exists(file)) continue;
            var layer = JsonSerializer.Deserialize<ScreenModel>(File.ReadAllText(file), JsonSerializerOptions.Web)
                ?? throw new InvalidDataException(file);
            foreach (var (id, rule) in layer.Pages) model.Pages[id] = rule;
            foreach (var (id, feature) in layer.Features) model.Features[id] = feature;
            danger.UnionWith(layer.DangerWords);
        }
        if (model.Pages.Count == 0 || danger.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("Invalid screen definitions");
        foreach (var (id, feature) in model.Features)
        {
            if (!feature.Area.Valid || feature.Include?.Any(string.IsNullOrWhiteSpace) == true)
                throw new InvalidDataException(id);
            if (feature.Template is not { } name) continue;
            if (name.Split('/', '\\').Any(part => part is "" or "." or ".." || part.Contains(':')))
                throw new InvalidDataException(name);
            var path = Path.Combine(local, name);
            if (!File.Exists(path)) path = Path.Combine(common, name);
            if (!File.Exists(path)) throw new FileNotFoundException("Missing template", name);
            model.Features[id] = feature with { Template = path };
        }
        foreach (var (id, rule) in model.Pages)
        {
            if (!Enum.IsDefined(rule.Layer) || rule.Layer == ScreenLayer.Unknown || rule.Required is not { Length: > 0 }
                || !rule.Required.Concat(rule.Excluded ?? []).All(model.Features.ContainsKey)
                || rule.Interactions?.Values.Any(area => !area.Valid) == true)
                throw new InvalidDataException(id);
        }
        return new ScreenModel { Pages = model.Pages, Features = model.Features, DangerWords = [.. danger] };
    }

    // Evidence is a set of matched feature IDs from one observation, independent of button availability.
    public ScreenState Recognize(IReadOnlySet<string> hits, bool overlayDetected = false)
    {
        bool Matches(PageRule rule) => rule.Required.All(hits.Contains) && rule.Excluded?.Any(hits.Contains) != true;
        if (Pages.Values.Any(p => p.Layer == ScreenLayer.Transition && Matches(p))) return new(null, Transition: true);

        string? Best(ScreenLayer layer, out bool ambiguous)
        {
            var matches = Pages.Where(p => p.Value.Layer == layer && Matches(p.Value))
                .OrderByDescending(p => p.Value.Priority).Take(2).ToArray();
            ambiguous = matches.Length == 2 && matches[0].Value.Priority == matches[1].Value.Priority;
            return ambiguous || matches.Length == 0 ? null : matches[0].Key;
        }

        var overlay = Best(ScreenLayer.Overlay, out var tied);
        return new(Best(ScreenLayer.BasePage, out _), overlay, UnknownOverlay: tied || overlayDetected && overlay == null);
    }
}
