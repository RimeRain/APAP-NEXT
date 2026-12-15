using ApapNext.Core;

namespace ApapNext.Games.AzurPromilia;

public readonly record struct HudSignalSnapshot(
    double HpGreenRatio,
    double AlertRedRatio,
    bool LikelyInCombat,
    bool LowHealth);

public static class CombatSignals
{
    public static HudSignalSnapshot ReadSnapshot(FramePacket frame)
    {
        var hpRect = AzurHudLayout.PlayerHpBar.ToClientRect(frame.Width, frame.Height);
        var skillRect = AzurHudLayout.SkillBar.ToClientRect(frame.Width, frame.Height);

        var hpGreen = FrameMetrics.ComputeColorRatio(
            frame, hpRect, (b, g, r) => g > 140 && g > r + 30 && g > b + 30, strideStep: 2);
        var alertRed = FrameMetrics.ComputeColorRatio(
            frame, skillRect, (b, g, r) => r > 170 && r > g + 50 && r > b + 50, strideStep: 3);

        return new HudSignalSnapshot(
            HpGreenRatio: hpGreen,
            AlertRedRatio: alertRed,
            LikelyInCombat: alertRed >= 0.08,
            LowHealth: hpGreen > 0.005 && hpGreen < 0.25);
    }
}
