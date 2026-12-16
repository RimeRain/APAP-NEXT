using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

/// <summary>Observe subscription delivery and the non-interactive receipt independently.
/// The countdown awards automatically. A late observer may only see the receipt.</summary>
internal sealed class DeliveryPopup
{
    public enum Decision { Other, Wait, Close, Review }

    private long _until;
    private long _firstFrame = -1;
    private long _seenAt;
    private long? _clickedAt;
    private Pixel? _hint;

    public void Reset()
    {
        _until = 0;
        _firstFrame = -1;
        _hint = null;
        _clickedAt = null;
    }

    public Decision Observe(Scene scene, PixelRect content, long now, out Pixel target)
    {
        target = default;
        if (scene.InCombat || scene.Overlay is "ap.cost" or "ap.reconnect" ||
            scene.Hits.ContainsKey("danger") || scene.Hits.ContainsKey("purchaseOffer"))
        {
            Reset();
            return scene.Overlay is "ap.subscription" or "ap.receipt" ? Decision.Review : Decision.Other;
        }
        if (scene.Overlay == "ap.subscription")
        {
            _firstFrame = -1;
            _until = now + 10000;
            return Decision.Wait;
        }
        if (scene.Overlay != "ap.receipt")
        {
            _firstFrame = -1;
            // Do not send Escape into the fade between the two panels.
            if (scene.Page == "ap.unknown" && (scene.Overlay is null or "ap.unknown") && now < _until)
                return Decision.Wait;
            Reset();
            return Decision.Other;
        }

        _until = now + 5000;
        if (_clickedAt is { } clicked) return now - clicked > 3500 ? Decision.Review : Decision.Wait;
        if (scene.Page != "ap.unknown" || scene.MiniMap != null || content.Width < 2 || content.Height < 2 ||
            !scene.Hits.TryGetValue("receiptTitle", out var title) ||
            !scene.Hits.TryGetValue("receiptBlank", out var hint) ||
            Math.Abs(title.Center.X - content.Center.X) > content.Width * .10 ||
            Math.Abs(hint.Center.X - content.Center.X) > content.Width * .08 ||
            Math.Abs(title.Center.Y - content.Y - content.Height * .325) > content.Height * .05 ||
            Math.Abs(hint.Center.Y - content.Y - content.Height * .75) > content.Height * .04)
        {
            _firstFrame = -1;
            return Decision.Review;
        }
        if (_firstFrame < 0 || now - _seenAt > 2200 || _hint is not { } last ||
            Math.Abs(last.X - hint.Center.X) > content.Width * .02 ||
            Math.Abs(last.Y - hint.Center.Y) > content.Height * .02)
        {
            _firstFrame = scene.FrameId;
            _seenAt = now;
            _hint = hint.Center;
            return Decision.Wait;
        }
        if (scene.FrameId == _firstFrame || now - _seenAt < 230) return Decision.Wait;
        // Click below the instruction, never on the row of items.
        target = new(content.Center.X, content.Y + (int)(content.Height * .83));
        _clickedAt = now;
        return Decision.Close;
    }
}
