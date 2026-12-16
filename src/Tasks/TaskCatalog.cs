using System.Collections.Immutable;
using APAPNext.Games.AzurPromilia.Combat;
using APAPNext.Games.AzurPromilia.Flight;
using APAPNext.Games.AzurPromilia.Navigation;

namespace APAPNext.Tasks;

public static class TaskCatalog
{
    public sealed record Entry(string Id, string Kind, bool RequiresRoute = false,
        bool RequiresRotation = false, bool RequiresManifest = false);

    public static ImmutableArray<Entry> Entries { get; } = [
        new("patrol", "patrol", RequiresRoute: true),
        new("shiny", "patrol", RequiresRoute: true, RequiresRotation: true),
        new("daily_chest", "snapshot", RequiresManifest: true),
        new("menu", "navigation")
    ];

    // Use the same schema checks as imports, including for programmatically constructed values.
    public static Entry Validate(string id, RouteSchema? route = null, FlightSpeedRef? speed = null,
        CombatRotation? rotation = null, DailyChestManifest? manifest = null, string? destination = null)
    {
        var entry = Entries.SingleOrDefault(e => e.Id == id) ?? throw new ArgumentException("Unknown task", nameof(id));
        if (entry.RequiresRoute)
        {
            ArgumentNullException.ThrowIfNull(route);
            ArgumentNullException.ThrowIfNull(speed);
            route.Validate();
            speed.Validate();
            if (entry.RequiresRotation) ArgumentNullException.ThrowIfNull(rotation);
            rotation?.Validate();
        }
        if (entry.RequiresManifest)
        {
            if (manifest?.Points is not { Count: > 0 }) throw new ArgumentException("Missing points", nameof(manifest));
            manifest.Validate();
        }
        if (entry.Id == "menu") ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        return entry;
    }
}
