using System;

namespace ApapNext.Games.AzurPromilia;

public enum CombatActionKind
{
    None,
    DismissSettlement,
    Dodge,
    SynergyCombo,
    CastUltimate,
    CastSkill,
    SwitchCharacter,
    NormalAttack
}

public sealed record CombatSnapshot(
    bool InCombat,
    bool SettlementVisible,
    bool DodgePromptVisible,
    bool SynergyPromptVisible,
    int ActiveSlot,
    bool ActiveSkillReady,
    bool ActiveUltimateReady,
    int ReadySwitchSlot = -1);

public sealed record CombatDecision(
    CombatActionKind Action,
    int TargetSlot = -1);

/// <summary>
/// Stateless live-frame combat decision evaluator.
/// Priority: Settlement > Dodge > Synergy/Combo > Ultimate > Skill > Switch > Normal Attack.
/// </summary>
public static class CombatPolicy
{
    public static CombatDecision Decide(CombatSnapshot snapshot)
    {
        if (snapshot.SettlementVisible)
            return new CombatDecision(CombatActionKind.DismissSettlement);

        if (!snapshot.InCombat)
            return new CombatDecision(CombatActionKind.None);

        if (snapshot.DodgePromptVisible)
            return new CombatDecision(CombatActionKind.Dodge);

        if (snapshot.SynergyPromptVisible)
            return new CombatDecision(CombatActionKind.SynergyCombo);

        if (snapshot.ActiveUltimateReady)
            return new CombatDecision(CombatActionKind.CastUltimate, snapshot.ActiveSlot);

        if (snapshot.ActiveSkillReady)
            return new CombatDecision(CombatActionKind.CastSkill, snapshot.ActiveSlot);

        if (snapshot.ReadySwitchSlot >= 0 && snapshot.ReadySwitchSlot != snapshot.ActiveSlot)
            return new CombatDecision(CombatActionKind.SwitchCharacter, snapshot.ReadySwitchSlot);

        return new CombatDecision(CombatActionKind.NormalAttack, snapshot.ActiveSlot);
    }
}
