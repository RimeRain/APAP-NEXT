using System.Security.Cryptography;
using System.Text.Json;
using OpenCvSharp;

namespace APAPNext.Games.AzurPromilia;

public sealed class WorldMap
{
    public string Id { get; }
    public Perception.PatrolMap? Patrol { get; }
    public Perception.EggSite[] EggSites { get; } = [];
    public double UnitsPerMeter { get; }
    public int Side => 8192;
    public byte[] Png { get; }
    private readonly Lazy<byte[]> preview;
    public byte[] PreviewJpeg => preview.Value;
    public IReadOnlyList<double[]> Pins { get; } = [];
    public string? Seed => Environment.GetEnvironmentVariable($"APAP_ANCHOR_{Id.ToUpperInvariant()}") ??
        (Id == "felis" ? Environment.GetEnvironmentVariable("APAP_ANCHOR") : null);

    public static WorldMap Load() => Load(Environment.GetEnvironmentVariable("APAP_MAP_ID") ?? "felis");

    public static WorldMap Load(string id)
    {
        var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "APAP-Next", "data", "maps");
        var mapDir = Environment.GetEnvironmentVariable("APAP_MAP_DIR")
            ?? (Directory.Exists(fallback) ? fallback : throw new InvalidDataException("未配置 APAP_MAP_DIR"));
        var pinsDir = Environment.GetEnvironmentVariable("APAP_PINS_DIR")
            ?? (Directory.Exists(fallback) ? fallback : null);
        return new(id, mapDir, pinsDir);
    }

    private WorldMap(string id, string folder, string? pinsFolder)
    {
        Id = id;
        var (units, imageHash, pinsHash) = id switch
        {
            "felis" => (3.2768, "BF973028BF21F8E4D41AB2A07E7F7B9D8E6A35918CAE8FD6D8144FDEEBC8FB40",
                "984017E3AE2C898CD4362D1243FDC171CA37B8CAB8017A39FCF09603A8516DBE"),
            "sprout_valley" => (3.900952, "726A0463FA42C393A283305D230FEA4C118DA66D0D9E898C2E5349A3E8CA2F4D",
                "FBBDA162447194CD532219CAF74A2D30E66CAA60C60CDB7A9F4DC6ACD5F70697"),
            _ => throw new InvalidDataException("未知 APAP_MAP_ID")
        };
        UnitsPerMeter = units;
        EggSites = ReadSites(folder, id);
        Patrol = Perception.PatrolMap.Load(folder, id);
        Png = Verified(Path.Combine(folder, id + ".png"), imageHash);
        preview = new(() => BuildPreview(Png), LazyThreadSafetyMode.ExecutionAndPublication);
        if (string.IsNullOrEmpty(pinsFolder)) return;
        using var doc = JsonDocument.Parse(Verified(Path.Combine(pinsFolder, $"z_cal_pins_{id}.json"), pinsHash));
        var root = doc.RootElement;
        if (root.GetProperty("schema").GetString() != "z_cal_pins_v1" || root.GetProperty("map_id").GetString() != id ||
            root.GetProperty("units_per_meter").GetDouble() != units) throw new InvalidDataException("地图标定不匹配");
        Pins = root.GetProperty("points").Deserialize<double[][]>() ?? throw new InvalidDataException("缺少标定点");
    }

    public static Perception.EggSite[] ReadSites(string folder, string id)
    {
        if (id is not ("felis" or "sprout_valley")) return [];
        string sites = Path.Combine(folder, $"egg-sites-v1-{id}.json");
        if (File.Exists(sites))
        {
            var hash = id == "felis" ? "12453CC1526C411BD852F1A29F83FE3E3FFBC0F91F540521ECC00CDA015618F1"
                : "762B4E91DFEDF07CDF966D9AFAB58DDD895FB96D2EEC9051CA9D01E30A735F87";
            try { return JsonSerializer.Deserialize<Perception.EggSite[]>(Verified(sites, hash)) ?? []; }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            { System.Diagnostics.Debug.WriteLine(ex); }
        }
        return [];
    }

    public static byte[] Verified(string path, string hash)
    {
        var bytes = File.ReadAllBytes(path);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != hash) throw new InvalidDataException("定位资产版本不符");
        return bytes;
    }

    private static byte[] BuildPreview(byte[] png)
    {
        using var full = Cv2.ImDecode(png, ImreadModes.Color);
        if (full.Empty()) return png;
        using var small = new Mat();
        Cv2.Resize(full, small, new Size(2048, 2048), 0, 0, InterpolationFlags.Area);
        Cv2.ImEncode(".jpg", small, out var jpeg, [new ImageEncodingParam(ImwriteFlags.JpegQuality, 85)]);
        return jpeg;
    }
}
