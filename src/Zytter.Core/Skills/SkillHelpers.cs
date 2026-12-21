using Zytter.Core.Battle;
using Zytter.Core.Rules;

namespace Zytter.Core.Skills;

/// <summary>技能效果公共助手。</summary>
public static class SkillHelpers
{
    /// <summary>技能魔法伤害标准结算：基础值 → 魔抗削减 → 魔法链。</summary>
    public static void DealMagic(BattleSession session, Combatant caster, Combatant target, int baseDamage, string? source = null)
    {
        int d = DamageCalculator.ComputeMagicDamage(session, caster, target, baseDamage);
        DamageCalculator.Magic(session, caster, target, d, isEquipmentPassive: false, source: source);
    }

    /// <summary>
    /// 原版幸运数字判定：掷 p∈[0,9]，p &lt;= 阈值则成功。
    /// 同时广播 LuckRollEvent（客户端全屏展示幸运数字）。
    /// </summary>
    public static bool LuckyRoll(BattleSession session, Combatant caster, string skillName, int threshold)
    {
        int rolled = session.Rng.Next(10);
        bool success = rolled <= threshold;
        session.Emit(new LuckRollEvent(session.NextSeq(), caster.Side, skillName, rolled, threshold, success));
        return success;
    }

    /// <summary>
    /// 百分比判定：掷 p∈[0,99]，p &lt; chancePercent 则成功（如 10 → 10%）。
    /// 用于 100 数字的幸运判定（刘晓释魔王怒），同样广播 LuckRollEvent 供客户端展示。
    /// </summary>
    public static bool PercentRoll(BattleSession session, Combatant caster, string skillName, int chancePercent)
    {
        int rolled = session.Rng.Next(100);
        bool success = rolled < chancePercent;
        session.Emit(new LuckRollEvent(session.NextSeq(), caster.Side, skillName, rolled, chancePercent, success, 100));
        return success;
    }

    /// <summary>行动力个位数（原版：<100 取个位，100~999 取后两位）。</summary>
    public static int ActionPowerDigit(double actionPower)
    {
        int x = (int)actionPower;
        return x < 100 ? x % 10 : x % 100;
    }
}
