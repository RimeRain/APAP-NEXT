using Apap.Core;
using Apap.Games.AzurPromilia.Vision;
using static Apap.Games.AzurPromilia.Vision.DeliveryPopup.Decision;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void Delivery()
    {
        var popup = new DeliveryPopup();
        var screen = new PixelRect(32, 45, 2560, 1440);
        var receipt = new Scene(5, "ap.unknown", "ap.receipt", new Dictionary<string, PixelRect>
        {
            ["receiptTitle"] = new(1272, 492, 80, 40),
            ["receiptBlank"] = new(1152, 1103, 320, 40)
        });
        var delivery = new Scene(1, "ap.unknown", "ap.subscription", new Dictionary<string, PixelRect>());
        var fade = delivery with { FrameId = 2, Overlay = null };
        Check(popup.Observe(delivery, screen, 0, out _) == Wait, "wait for automatic subscription payout");
        Check(popup.Observe(fade, screen, 900, out _) == Wait, "no Escape during delivery fade");
        Check(popup.Observe(receipt, screen, 1300, out _) == Wait, "first receipt cannot click");
        Check(popup.Observe(receipt, screen, 1600, out _) == Wait, "static capture cannot confirm a second frame");
        Check(popup.Observe(receipt with { FrameId = 6 }, screen, 1700, out var click) == DeliveryPopup.Decision.Close &&
            click == new Pixel(1312, 1240), "confirmed receipt clicks once below the prompt within client offset");
        Check(popup.Observe(receipt with { FrameId = 7 }, screen, 2750, out _) == Wait, "no repeated click");
        Check(popup.Observe(receipt with { FrameId = 8 }, screen, 6300, out _) == Review, "persistent receipt stops clicking");
        Check(popup.Observe(fade with { Page = "ap.world" }, screen, 6500, out _) == Other, "return to the activity");
        foreach (var hit in new[] { "danger", "purchaseOffer", "combat", "minimap" })
        {
            var blocked = receipt with { Hits = new Dictionary<string, PixelRect>(receipt.Hits) { [hit] = new(0, 0, 5, 5) } };
            popup.Reset();
            popup.Observe(receipt, screen, 0, out _);
            Check(popup.Observe(blocked with { FrameId = 6 }, screen, 500, out _) != DeliveryPopup.Decision.Close, "reject " + hit);
        }
        foreach (var key in new[] { "receiptTitle", "receiptBlank" })
        {
            var missing = receipt.Hits.Where(x => x.Key != key).ToDictionary();
            popup.Reset();
            popup.Observe(receipt, screen, 0, out _);
            Check(popup.Observe(receipt with { FrameId = 6, Hits = missing }, screen, 420, out _) != DeliveryPopup.Decision.Close, "require " + key);
            missing[key] = new(55, 70, 120, 50);
            popup.Observe(receipt, screen, 600, out _);
            Check(popup.Observe(receipt with { FrameId = 8, Hits = missing }, screen, 970, out _) != DeliveryPopup.Decision.Close, "wrong area " + key);
        }
    }
}
