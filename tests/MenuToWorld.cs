using Apap.Core;
using Apap.Games.AzurPromilia.Vision;
using static Apap.Games.AzurPromilia.Vision.MenuReturn.Action;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void MenuToWorld()
    {
        var exit = new MenuReturn();
        Scene menu = new(1, "ap.menu", null, new Dictionary<string, PixelRect> { ["daily"] = default });
        Scene hud = new(8, "ap.world", null, new Dictionary<string, PixelRect> { ["minimap"] = new(1, 1, 184, 184) });
        Check(exit.Check(hud, 0) == Continue, "world does not toggle menu");
        Check(exit.Check(menu with { Overlay = "ap.cost" }, 0) == Continue, "leave protected dialog alone");
        Check(exit.Check(menu, 10) == Escape, "close system menu with ESC");
        Check(exit.Check(menu, 1800) == Wait, "no repeated key on same capture");
        Check(exit.Check(menu with { FrameId = 2 }, 1810) == Escape, "retry an unchanged visible menu");
        Check(exit.Check(menu with { Page = "ap.unknown" }, 2390) == Wait, "ignore menu fade");
        Check(exit.Check(hud, 2540) == Wait && exit.Check(hud, 2690) == Wait, "wait for fresh HUD");
        Check(exit.Check(hud with { FrameId = 10 }, 2820) == Continue, "safe to navigate after HUD confirmation");
        for (int i = 0; i < 3; i++)
            Check(exit.Check(menu with { FrameId = i + 11 }, 3000 + 1800 * i) == Escape, "bounded retry");
        Check(exit.Check(menu with { FrameId = 19 }, 9400) == Review, "do not divert patrol to daily or mail");
    }
}
