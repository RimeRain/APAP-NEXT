using System.Collections.Generic;

namespace ApapNext.Games.AzurPromilia;

public sealed record GameActionSpec(ushort? VirtualKey = null, double? ClickNx = null, double? ClickNy = null);

public static class AzurActionBindings
{
    public const ushort KeyEscape = 0x1B;
    public const ushort KeySpace = 0x20;
    public const ushort KeyShift = 0x10;
    public const ushort KeyCtrl = 0x11;
    public const ushort KeyW = 0x57;
    public const ushort KeyA = 0x41;
    public const ushort KeyS = 0x53;
    public const ushort KeyD = 0x44;
    public const ushort KeyM = 0x4D;
    public const ushort KeyF = 0x46;
    public const ushort KeyT = 0x54;

    private static readonly Dictionary<string, GameActionSpec> TransitionActions = new()
    {
        ["world_to_bigmap"] = new(VirtualKey: KeyM),
        ["bigmap_to_world"] = new(VirtualKey: KeyEscape),
        ["world_to_menu"] = new(VirtualKey: KeyEscape),
        ["menu_to_world"] = new(VirtualKey: KeyEscape),
        ["menu_to_mail"] = new(ClickNx: 0.08, ClickNy: 0.56),
        ["mail_to_menu"] = new(VirtualKey: KeyEscape),
        ["world_to_daily"] = new(ClickNx: 0.92, ClickNy: 0.08),
        ["menu_to_daily"] = new(ClickNx: 0.22, ClickNy: 0.35),
        ["daily_to_world"] = new(VirtualKey: KeyEscape),
        ["popup_dismiss"] = new(VirtualKey: KeyEscape)
    };

    public static bool TryGetTransitionAction(string transitionId, out GameActionSpec spec) =>
        TransitionActions.TryGetValue(transitionId, out spec!);
}
