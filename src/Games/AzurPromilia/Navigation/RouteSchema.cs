using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using APAPNext.Games.AzurPromilia.Flight;

namespace APAPNext.Games.AzurPromilia.Navigation;

[method: JsonConstructor]
public readonly record struct RoutePoint(double X, double Y)
{
    internal bool IsValid => double.IsFinite(X) && double.IsFinite(Y);
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(Teleport), nameof(Teleport))]
[JsonDerivedType(typeof(Takeoff), nameof(Takeoff))]
[JsonDerivedType(typeof(VerticalHold), nameof(VerticalHold))]
[JsonDerivedType(typeof(FlyWaypoint), nameof(FlyWaypoint))]
[JsonDerivedType(typeof(GroundMove), nameof(GroundMove))]
[JsonDerivedType(typeof(ObserveSnapshot), nameof(ObserveSnapshot))]
public abstract record RouteStep;

public sealed record Teleport(string TpId, RoutePoint ClickPos, RoutePoint LandingPos) : RouteStep;
public sealed record Takeoff : RouteStep;
public sealed record VerticalHold(VerticalDirection Direction, int DurationMs) : RouteStep;
public abstract record Movement(double X, double Y, double ArrivalRadius) : RouteStep;
public sealed record FlyWaypoint(double X, double Y, double ArrivalRadius, string CruiseMode)
    : Movement(X, Y, ArrivalRadius);
public sealed record GroundMove(double X, double Y, double ArrivalRadius) : Movement(X, Y, ArrivalRadius);
public sealed record ObserveSnapshot(string PointId, double TargetYawDeg, string PitchResetPreset, int SettleMs)
    : RouteStep;

// 全部坐标和半径均为 MapId 对应底图的原生单位。
public sealed record RouteSchema(string MapId, ImmutableArray<RouteStep> Steps)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        AllowOutOfOrderMetadataProperties = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter<VerticalDirection>(allowIntegerValues: false) }
    };

    public static RouteSchema Parse(string json)
    {
        var route = JsonSerializer.Deserialize<RouteSchema>(json, Options) ?? throw new JsonException();
        route.Validate();
        return route;
    }

    public string ToJson()
    {
        Validate();
        return JsonSerializer.Serialize(this, Options);
    }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(MapId) || Steps.IsDefaultOrEmpty)
            throw new JsonException("Route requires mapId and steps.");

        for (int i = 0; i < Steps.Length; i++)
        {
            bool valid = Steps[i] switch
            {
                Teleport t => !string.IsNullOrWhiteSpace(t.TpId) && t.ClickPos.IsValid && t.LandingPos.IsValid,
                Takeoff => true,
                VerticalHold h => Enum.IsDefined(h.Direction) && h.DurationMs > 0,
                FlyWaypoint f => ValidMove(f) && !string.IsNullOrWhiteSpace(f.CruiseMode),
                GroundMove g => ValidMove(g),
                ObserveSnapshot s => !string.IsNullOrWhiteSpace(s.PointId) && double.IsFinite(s.TargetYawDeg)
                    && !string.IsNullOrWhiteSpace(s.PitchResetPreset) && s.SettleMs >= 0,
                _ => false
            };
            if (!valid) throw new JsonException($"Invalid route step at index {i}.");
        }

        static bool ValidMove(Movement m) => double.IsFinite(m.X) && double.IsFinite(m.Y)
            && double.IsFinite(m.ArrivalRadius) && m.ArrivalRadius > 0;
    }
}
