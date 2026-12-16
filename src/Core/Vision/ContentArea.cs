namespace APAPNext.Core.Vision;

public static class ContentArea
{
    // Only trim matching dark strips on opposing edges. Keep dark scenes intact.
    public static Viewport Detect(byte[] pixels, int stride, Viewport client)
    {
        int Border(bool vertical)
        {
            var depth = vertical ? client.Width : client.Height;
            var span = vertical ? client.Height : client.Width;
            int Scan(bool reverse)
            {
                for (var i = 0; i < depth / 4; i++)
                {
                    var axis = reverse ? depth - 1 - i : i;
                    for (var n = 1; n < 32; n++)
                    {
                        var cross = n * span / 32;
                        var offset = (client.Top + (vertical ? cross : axis)) * stride +
                            (client.Left + (vertical ? axis : cross)) * 4;
                        if ((pixels[offset] | pixels[offset + 1] | pixels[offset + 2]) > 7) return i;
                    }
                }
                return 0;
            }
            var a = Scan(false);
            if (a < 3) return 0;
            var b = Scan(true);
            return Math.Abs(a - b) <= 2 ? Math.Min(a, b) : 0;
        }
        var x = Border(true);
        var y = Border(false);
        return new Viewport(client.Left + x, client.Top + y, client.Width - 2 * x, client.Height - 2 * y);
    }
}
