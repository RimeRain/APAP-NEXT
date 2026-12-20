using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

/// <summary>Single in-flight crop. Only the control loop may commit a completed reading.</summary>
internal sealed class FlightHud(ReadText read, string locale, FlightSpeed speed, Func<bool>? sprint)
{
    private long _blockedUntil, _next, _foodAt, _at, _capture;
    private Task<int>? _pending;

    public void Observe(Frame frame, Scene scene, RunContext run, CancellationToken token, bool cruising)
    {
        long now = frame.CapturedMs;
        if (sprint?.Invoke() == true) _blockedUntil = now + 3000;
        if (!scene.Flying || scene.InCombat || scene.Page != "ap.world" || scene.Overlay != null ||
            now < _blockedUntil || now < _foodAt) return;
        _foodAt = now + 350;
        var area = frame.Content;
        double scale = area.Height / 1080d;
        int X(int x) => area.Center.X + (int)Math.Round((x - 960) * scale);
        int Y(int y) => area.Y + (int)Math.Round(y * scale);
        double food = Food(frame, X(1118), Y(836));
        speed.Food(food);
        if (_pending is { IsCompleted: true } result)
        {
            _pending = null;
            if (result.IsCompletedSuccessfully && _capture == frame.CaptureId && _at >= _blockedUntil && now - _at < 2500 &&
                result.Result is > 0 and var panel && speed.Observe(_at, panel, DateTimeOffset.UtcNow))
                run.Log.Add("nav.flightSpeed", $"panel={panel} base={speed.Estimate?.Base} stacking={speed.Estimate?.Stacking}");
        }
        if (!cruising || food != 1 || _pending != null || now < _next) return;
        var box = new PixelRect(X(1120), Y(778), X(1194) - X(1120), Y(812) - Y(778));
        var digits = SpeedDigits(frame, box);
        if (digits == null) return;
        _at = now;
        _capture = frame.CaptureId;
        _next = now + 3000;
        _pending = Task.Run(async () =>
        {
            using var owned = digits;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(1200);
            try
            {
                var hits = await read(owned, owned.Content, locale, timeout.Token).ConfigureAwait(false);
                var values = hits.Select(h => h.Text.Replace(" ", "").Trim())
                    .Where(s => s.Length is 3 or 4 && s.All(char.IsAsciiDigit))
                    .Select(s => int.Parse(s, System.Globalization.CultureInfo.InvariantCulture))
                    .Where(v => v is >= 300 and <= 2500).ToArray();
                return values.Length == 1 ? values[0] : 0;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return 0; }
        });
    }

    // Green numerals on a translucent panel. Isolate them before OCR so scenery
    // cannot append characters. The worker only owns this small image.
    private static Frame? SpeedDigits(Frame frame, PixelRect box)
    {
        if (box.Width < 1 || box.Height < 1 ||
            box.Intersect(new(0, 0, frame.Width, frame.Height)) != box) return null;
        int stride = box.Width * 4;
        var pixels = new byte[stride * box.Height];
        Array.Fill(pixels, (byte)255);
        for (int y = 0; y < box.Height; y++)
        for (int x = 0; x < box.Width; x++)
        {
            int i = (box.Y + y) * frame.Stride + (box.X + x) * 4;
            int b = frame.Pixels[i], g = frame.Pixels[i + 1], r = frame.Pixels[i + 2];
            if (g <= 138 || g - r <= 63 || b <= 78 || g - b is <= 11 or >= 90 || b - r <= 31) continue;
            int j = y * stride + x * 4;
            pixels[j] = pixels[j + 1] = pixels[j + 2] = 0;
        }
        return new(frame.WindowId, frame.Sequence, frame.CapturedMs, box.Width, box.Height, stride,
            pixels, new(0, 0, box.Width, box.Height), frame.Source, pooled: false);
    }

    private static double Food(Frame frame, int x, int y)
    {
        if (x < 2 || x + 2 >= frame.Width || y < 1 || y + 1 >= frame.Height) return 0;
        int green = 0, yellow = 0, red = 0;
        for (int j = y - 1; j <= y + 1; j++)
        for (int i = x - 2; i <= x + 2; i++)
        {
            int k = j * frame.Stride + 4 * i;
            int b = frame.Pixels[k], g = frame.Pixels[k + 1], r = frame.Pixels[k + 2];
            if (Math.Abs(r - 73) <= 22 && Math.Abs(g - 209) <= 22 && Math.Abs(b - 159) <= 22) green++;
            else if (r >= 233 && g >= 213 && Math.Abs(b - 167) <= 22) yellow++;
            else if (r >= 160 && r - g >= 75 && r - b >= 75 && Math.Abs(g - b) < 35) red++;
        }
        return green >= 9 ? 1 : yellow >= 9 ? .8 : red >= 9 ? .5 : 0;
    }
}
