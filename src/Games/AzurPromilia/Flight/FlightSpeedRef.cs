using System.Text.Json;

namespace APAPNext.Games.AzurPromilia.Flight;

public sealed record FlightSpeedRef(int SchemaVersion, int ObservedCruise, int Samples,
    int Spread, DateTimeOffset ConfirmedAt, string Policy)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false
    };

    public static FlightSpeedRef Parse(string json)
    {
        var speed = JsonSerializer.Deserialize<FlightSpeedRef>(json, Options) ?? throw new JsonException();
        speed.Validate();
        return speed;
    }

    public static FlightSpeedRef Load(string path) => Parse(File.ReadAllText(path));

    public void Save(string path)
    {
        Validate();
        File.WriteAllText(path, JsonSerializer.Serialize(this, Options));
    }

    public void Validate()
    {
        if (SchemaVersion != 2 || ObservedCruise is < 300 or > 2500 || Samples <= 0 ||
            Spread < 0 || ConfirmedAt == default || string.IsNullOrWhiteSpace(Policy))
            throw new JsonException("Invalid flight speed reference (schema 2).");
    }
}
