using ApapNext.Games.AzurPromilia;
using Xunit;

namespace ApapNext.Core.Tests;

public sealed class CombatAndDiscoveryTests
{
    [Fact]
    public void CombatPolicy_PreemptsNormalLoopWithSettlementDodgeAndSynergy()
    {
        var settle = CombatPolicy.Decide(new CombatSnapshot(
            InCombat: true, SettlementVisible: true, DodgePromptVisible: true, SynergyPromptVisible: true,
            ActiveSlot: 0, ActiveSkillReady: true, ActiveUltimateReady: true));
        Assert.Equal(CombatActionKind.DismissSettlement, settle.Action);

        var dodge = CombatPolicy.Decide(new CombatSnapshot(
            InCombat: true, SettlementVisible: false, DodgePromptVisible: true, SynergyPromptVisible: true,
            ActiveSlot: 0, ActiveSkillReady: true, ActiveUltimateReady: true));
        Assert.Equal(CombatActionKind.Dodge, dodge.Action);

        var synergy = CombatPolicy.Decide(new CombatSnapshot(
            InCombat: true, SettlementVisible: false, DodgePromptVisible: false, SynergyPromptVisible: true,
            ActiveSlot: 0, ActiveSkillReady: true, ActiveUltimateReady: true));
        Assert.Equal(CombatActionKind.SynergyCombo, synergy.Action);
    }

    [Fact]
    public void CombatPolicy_SwitchesCharacterWhenSkillsOnCooldown_ElseAttacks()
    {
        var sw = CombatPolicy.Decide(new CombatSnapshot(
            InCombat: true, SettlementVisible: false, DodgePromptVisible: false, SynergyPromptVisible: false,
            ActiveSlot: 0, ActiveSkillReady: false, ActiveUltimateReady: false, ReadySwitchSlot: 2));
        Assert.Equal(CombatActionKind.SwitchCharacter, sw.Action);
        Assert.Equal(2, sw.TargetSlot);

        var atk = CombatPolicy.Decide(new CombatSnapshot(
            InCombat: true, SettlementVisible: false, DodgePromptVisible: false, SynergyPromptVisible: false,
            ActiveSlot: 0, ActiveSkillReady: false, ActiveUltimateReady: false, ReadySwitchSlot: -1));
        Assert.Equal(CombatActionKind.NormalAttack, atk.Action);
    }

    [Fact]
    public void KiboDiscoveryTracker_ProjectsBearingAndDeduplicatesMonotonically()
    {
        var (wx, wz) = KiboDiscoveryTracker.ProjectSighting(100, 200, bearingDegClockwiseNorth: 90.0, distanceMeters: 10.0);
        Assert.InRange(wx, 109.9, 110.1);
        Assert.InRange(wz, 199.9, 200.1);

        var tracker = new KiboDiscoveryTracker(mergeRadiusMeters: 10.0, confirmThreshold: 2);
        var r1 = tracker.RecordSighting(new FrameSighting(1, DiscoveryKind.KiboEgg, 100, 200, 90.0, 10.0, 0.80, "yolo"));
        Assert.Equal(DiscoveryStatus.Candidate, r1.Status);
        Assert.Single(tracker.Records);

        // Second sighting nearby merges and upgrades to Confirmed
        var r2 = tracker.RecordSighting(new FrameSighting(2, DiscoveryKind.KiboEgg, 100, 200, 92.0, 11.0, 0.92, "yolo"));
        Assert.Equal(r1.Id, r2.Id);
        Assert.Equal(DiscoveryStatus.Confirmed, r2.Status);
        Assert.Equal(2, r2.ObservationCount);
        Assert.Single(tracker.Records);

        // Low-confidence third sighting never downgrades Confirmed status
        var r3 = tracker.RecordSighting(new FrameSighting(3, DiscoveryKind.KiboEgg, 100, 200, 88.0, 9.5, 0.40, "yolo"));
        Assert.Equal(DiscoveryStatus.Confirmed, r3.Status);
        Assert.Equal(0.92, r3.MaxConfidence, 2);

        // Different kind at same spot stays separate
        var kibo = tracker.RecordSighting(new FrameSighting(4, DiscoveryKind.SpecialKibo, 100, 200, 90.0, 10.0, 0.88, "yolo"));
        Assert.NotEqual(r1.Id, kibo.Id);
        Assert.Equal(2, tracker.Records.Count);
    }
}
