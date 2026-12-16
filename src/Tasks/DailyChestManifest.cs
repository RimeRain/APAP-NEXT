using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using APAPNext.Games.AzurPromilia.Navigation;

namespace APAPNext.Tasks;

public sealed record DailyChestManifest(IReadOnlyList<DailyChestManifest.Point> Points)
{
    public sealed record Point(string PointId, string Region, string TpId, double TargetYawDeg,
        string PitchResetAction, int SettleMs, string Note = "", string? MapId = null, GroundMove? Approach = null);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    public static DailyChestManifest Parse(string json)
    {
        var manifest = JsonSerializer.Deserialize<DailyChestManifest>(json, Json) ?? throw new JsonException();
        manifest.Validate();
        return manifest;
    }

    public string ToJson()
    {
        Validate();
        return JsonSerializer.Serialize(this, Json);
    }

    internal void Validate()
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var point in Points)
        {
            if (point is null || string.IsNullOrWhiteSpace(point.Region) || string.IsNullOrWhiteSpace(point.TpId)
                || string.IsNullOrWhiteSpace(point.PitchResetAction) || point.SettleMs < 0
                || point.TargetYawDeg is not (>= 0 and < 360) || !ids.Add(point.PointId))
                throw new JsonException("Invalid or duplicate daily chest point");
            ValidateId(point.PointId);
            if (point.Approach != null) new RouteSchema(point.MapId ?? "", [point.Approach]).Validate();
        }
    }

    private static void ValidateId(string id)
    {
        if (!Regex.IsMatch(id, @"\A[\p{L}\p{Nd}_-]{1,128}\z") ||
            Regex.IsMatch(id, @"\A(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new JsonException("Invalid screenshot file name");
    }

    public static string CapturePath(string dataRoot, DateOnly day, string pointId)
    {
        ValidateId(pointId);
        return Path.Combine(dataRoot, "captures", "daily_chest", day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), pointId + ".jpg");
    }
}
