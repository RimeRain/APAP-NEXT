using APAPNext.Core.Vision;
using OpenCvSharp;

namespace APAPNext.Games.AzurPromilia.Perception;

public enum MapLayer { Unknown, Adventure, World }

public sealed record AdventureMap(MapLayer Layer, string? Region, OcrLine? WorldButton,
    OcrLine? Felis, OcrLine? Valley)
{
    public static string Name(string id) => id switch
    {
        "felis" => "弗利斯城邦",
        "sprout_valley" => "新芽山谷",
        _ => throw new InvalidDataException("未知地图区域")
    };

    public string Label => Layer == MapLayer.World ? "世界地图" :
        Region != null ? Name(Region) : "冒险地图（区域未确认）";

    public bool CanAnchor(string target) => CanDrag(target);
    public bool TitleConflict { get; init; }
    public bool MarkingPanel { get; init; }

    // The caller has already registered the viewport against the selected atlas.
    public bool CanDrag(string registeredMap) => Layer == MapLayer.Adventure && !MarkingPanel && !TitleConflict &&
        (Region == null || Region == registeredMap);

    public OcrLine? ButtonFor(string target) => Layer switch
    {
        MapLayer.Adventure when Region != null && Region != target => WorldButton,
        MapLayer.World when target == "felis" => Felis,
        MapLayer.World when target == "sprout_valley" => Valley,
        _ => null
    };

    private static bool Has(OcrLine line, string label) => line.Confidence >= .8 &&
        line.Text.Replace(" ", "").Contains(label, StringComparison.Ordinal);

    private static OcrLine? Unique(IEnumerable<OcrLine> lines, string label)
    {
        var hits = lines.Where(l => Has(l, label)).Take(2).ToArray();
        return hits.Length == 1 ? hits[0] : null;
    }

    private static string Joined(OcrLine[] lines) =>
        string.Concat(lines.Where(l => l.Confidence >= .8).Select(l => l.Text)).Replace(" ", "");

    public static AdventureMap Resolve(OcrLine[] title, OcrLine[] banner, OcrLine[] corner, OcrLine[] entries)
    {
        var top = Joined(title);
        var bottom = Joined(corner);
        var names = Joined(banner);
        bool world = top.Contains("世界地图");
        var button = Unique(corner, "世界地图");
        bool adventure = bottom.Contains("世界地图") || bottom.Contains("创建并追踪") ||
            top.Contains("冒险地图");
        bool city = names.Contains(Name("felis"));
        bool valley = names.Contains(Name("sprout_valley"));
        var a = Unique(entries, Name("felis"));
        var b = Unique(entries, Name("sprout_valley"));
        if (!adventure && (world || a != null && b != null))
            return new(MapLayer.World, null, null, a, b);
        if (!world && (adventure || city != valley))
            return new(MapLayer.Adventure, city == valley ? null : city ? "felis" : "sprout_valley", button, null, null)
                { MarkingPanel = bottom.Contains("创建并追踪"), TitleConflict = city && valley };
        return new(MapLayer.Unknown, null, null, null, null);
    }

    public static AdventureMap Read(RoiOcr reader, FrameSnapshot frame, CancellationToken token)
    {
        var area = frame.Content;
        OcrLine[] ReadBox(double x, double y, double w, double h) =>
            reader.Read(frame, new Rect((int)(x * area.Width), (int)(y * area.Height),
                (int)(w * area.Width), (int)(h * area.Height)), token).ToArray();
        var corner = ReadBox(.82, .80, .18, .20);
        var title = ReadBox(0, 0, .25, .15);
        var banner = ReadBox(.35, .01, .30, .11);
        var view = Resolve(title, banner, corner, []);
        if (view.Layer == MapLayer.Adventure) return view;
        // Keep each OCR crop below half a frame. Bounds are relative to visible content.
        return Resolve(title, banner, corner, [.. ReadBox(.12, .18, .76, .36), .. ReadBox(.12, .54, .76, .36)]);
    }
}
