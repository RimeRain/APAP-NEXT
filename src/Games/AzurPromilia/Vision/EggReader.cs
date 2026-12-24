using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

public sealed record EggReceipt(string Card, string Loot, PixelRect Center, PixelRect Side)
{
    public PixelRect? ChangedFrom(EggReceipt before) =>
        Card.Length != 0 && before.Card.Length == 0 ? Center :
        Loot.Length != 0 && before.Loot.Length == 0 ? Side : null;
}

public sealed class EggReader : IDisposable
{
    private sealed record Words(string[] Egg, string[] Loot, string[] Deny);
    private readonly Words _words;
    private readonly Mat _key;
    private readonly GameSession _game;

    public EggReader(string content, GameSession game)
    {
        _game = game;
        string language = game.Settings.GameLocale == "ja-JP" ? "ja-JP" : "zh-CN";
        _words = JsonFile.Read<Words>(Path.Combine(content, "visual", language, "egg.json"));
        _key = Cv2.ImDecode(File.ReadAllBytes(Path.Combine(content, "icons", "common", "interact-f.png")),
            ImreadModes.Grayscale);
    }

    private static PixelRect Area(PixelRect c, int x, int y, int w, int h, bool left = false)
    {
        double k = c.Height / 1080d;
        int x0 = left ? c.X : c.Center.X - (int)Math.Round(960 * k);
        return new PixelRect(x0 + (int)Math.Round(x * k), c.Y + (int)Math.Round(y * k),
            (int)Math.Round(w * k), (int)Math.Round(h * k)).Intersect(c);
    }

    private int? KeyY(Frame frame, PixelRect area)
    {
        if (_key.Empty() || area.Width == 0 || area.Height == 0) return null;
        using var image = frame.View();
        using var crop = image.Crop(area);
        using var gray = crop.Gray();
        using var normalized = new Mat();
        Cv2.Resize(gray, normalized, new Size(360, 210));
        using var strip = new Mat(normalized, new Rect(0, 0, 80, 210));
        using var scores = new Mat();
        Cv2.MatchTemplate(strip, _key, scores, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(scores, out _, out double score, out _, out Point best);
        return score < .88 ? null : area.Y + (int)Math.Round((best.Y + _key.Height * .5) * area.Height / 210);
    }

    public async ValueTask<bool> Prompt(Frame frame, CancellationToken token)
    {
        var area = Area(frame.Content, 1100, 530, 360, 210);
        if (area.Width == 0 || area.Height == 0) return false;
        string key = _game.Settings.Bindings["interact"];
        int? marker = key == "F" ? KeyY(frame, area) : null;
        var hits = await _game.ReadHudText(frame, area, _game.Settings.GameLocale, token).ConfigureAwait(false);
        double scale = frame.Content.Height / 1080d;
        return Active(hits, area, marker, key, scale) ||
            Active(_game.RecheckText(frame, area, token), area, marker, key, scale);
    }

    private bool Active(IReadOnlyList<TextHit> hits, PixelRect area, int? marker, string key, double scale)
    {
        var lines = InteractionRows.Lines(hits.Where(h => h.Score >= .5), area);
        int count = 0;
        foreach (var row in lines)
        {
            if (!_words.Egg.Any(row.Text.Contains) || _words.Deny.Any(row.Text.Contains)) continue;
            if (marker is int y ? Math.Abs(row.Bounds.Center.Y - y) <= 28 * scale :
                hits.Any(h => h.Score >= .5 && h.Bounds.X <= area.X + 110 * scale &&
                    Math.Abs(h.Bounds.Center.Y - row.Bounds.Center.Y) <= 24 * scale &&
                    h.Text.TrimStart('[', '(', ' ').StartsWith(key, StringComparison.OrdinalIgnoreCase))) count++;
        }
        return count == 1;
    }

    public async ValueTask<EggReceipt> Reward(Frame frame, CancellationToken token)
    {
        var center = Area(frame.Content, 768, 410, 384, 379);
        var side = Area(frame.Content, 25, 490, 355, 280, true);
        async ValueTask<string> Egg(PixelRect region, bool loot)
        {
            var hits = await _game.ReadHudText(frame, region, _game.Settings.GameLocale, token).ConfigureAwait(false);
            string? Match(IReadOnlyList<TextHit> words)
            {
                var lines = InteractionRows.Lines(words.Where(h => h.Score >= .5), region);
                return lines.Where(l => loot || Math.Abs(l.Bounds.Center.X - region.Center.X) < region.Width * .32)
                    .Select(l => l.Text.Replace(" ", "")).FirstOrDefault(t => _words.Egg.Any(t.Contains) &&
                        !_words.Deny.Any(t.Contains) && (!loot || _words.Loot.Any(t.Contains)));
            }
            return Match(hits) ?? Match(_game.RecheckText(frame, region, token)) ?? "";
        }
        return new(await Egg(center, false).ConfigureAwait(false), await Egg(side, true).ConfigureAwait(false), center, side);
    }

    public static byte[]? Evidence(Frame frame, PixelRect region)
    {
        try { return Encode(frame, region); }
        catch (Exception e) when (e is OpenCVException or ArgumentException or ObjectDisposedException) { return null; }
    }

    private static byte[] Encode(Frame frame, PixelRect region)
    {
        using var view = frame.View();
        using var crop = view.Crop(region);
        using var bgr = new Mat();
        Cv2.CvtColor(crop, bgr, ColorConversionCodes.BGRA2BGR);
        return bgr.ToBytes(".jpg", [new ImageEncodingParam(ImwriteFlags.JpegQuality, 88)]);
    }

    public void Dispose() => _key.Dispose();
}
