using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

/// <summary>The map pin and the actual flight origin are two different locations.</summary>
internal sealed record BossDeparture(string Name, WorldPoint Pin, WorldPoint Landing, int Samples);

internal sealed record BossDepartures(string MapId, string Revision, double MetersPerPixel, BossDeparture[] Sites,
    string? Locale = null)
{
    // Patch only unedited first-generation imports in memory. The original files and editor hashes stay intact.
    internal Route Resolve(Route route, AtlasInfo atlas)
    {
        if (atlas.Id != MapId || atlas.Revision != Revision || !atlas.HasImage ||
            atlas.MetersPerPixel != MetersPerPixel || route.MapId != MapId || route.MapVersion != atlas.Version ||
            route.Revision != 1 || !route.Flight || route.PreviewOnly || route.Points.Length == 0 ||
            !route.Id.StartsWith($"apap-{MapId}-", StringComparison.Ordinal) ||
            route.Points[0] is not { Kind: WaypointKind.Takeoff, Teleport: null } first || Sites == null)
            return route;

        var options = Sites.Where(s => s != null && !string.IsNullOrWhiteSpace(s.Name) && s.Name.Length <= 64 &&
            s.Samples >= 3 && atlas.Contains(s.Pin) && atlas.Contains(s.Landing) &&
            s.Pin.DistanceTo(first.Position) < .25 && s.Pin.DistanceTo(s.Landing) <= 100 &&
            first.Interaction.EndsWith(s.Name, StringComparison.Ordinal)).Take(2).ToArray();
        if (options.Length != 1) return route;
        var site = options[0];
        var points = route.Points.ToArray();
        points[0] = first with { X = site.Landing.X, Y = site.Landing.Y, Teleport = site.Pin, BossName = site.Name,
            BossLocale = Locale };
        return route with { Points = points };
    }
}

/// <summary>A free transport button is actionable only on the intended map detail.</summary>
internal static class DepartureCheck
{
    internal static bool Matches(Scene scene, MapFix? view, Pixel center, WorldPoint marker,
        string? bossName, bool selected)
    {
        if (scene.Overlay != "ap.teleport" || scene.Page is not ("ap.map" or "ap.region") ||
            scene.Hits.ContainsKey("danger") || scene.Hits.ContainsKey("transportCost") ||
            view == null || view.Unproject(center).DistanceTo(marker) > 3)
            return false;
        if (string.IsNullOrWhiteSpace(bossName)) return scene.Hits.ContainsKey("teleportTitle");
        // A boss panel doesn't carry a normal node title. Require a fresh pin selection,
        // the destination name, and the actual transport button, never a challenge/track action.
        return selected && scene.Hits.ContainsKey("teleport") &&
            LabelMatches(scene.PanelLabels, bossName);
    }

    // Windows OCR at 4K can fuse the boss portrait icon with the first character of the title,
    // so allow matching the >=2-char suffix once the map center is already locked within 3m.
    internal static bool LabelMatches(IReadOnlyList<string> labels, string bossName)
    {
        string target = TextMatch.Compact(bossName);
        if (target.Length == 0) return false;
        string? clipped = target.Length >= 3 ? target[1..] : null;
        return labels.Any(text =>
            text.Contains(target, StringComparison.Ordinal) ||
            clipped != null && text.Contains(clipped, StringComparison.Ordinal));
    }
}
