using Zytter.Core.Data;

namespace Zytter.Client;

/// <summary>
/// 结晶之力激活后的技能文本（复刻原版 GetSkillUp.UpdateSkillDescribe）：
/// 按英雄与所选分支返回对应强化的技能描述，并同步郈与却与郑心予的技能魔法消耗变化。
/// 未受当前分支强化的技能会去掉原描述里的「【激活结晶之力】…」未激活提示。
/// </summary>
public static class CrystalSkillText
{
    /// <summary>当前分支下的实际技能魔法消耗（-2 类最低为 0）。</summary>
    public static int MpCost(int heroId, int branch, SkillSlot slot, SkillDefinition skill)
    {
        if (heroId == 6 && branch == 1 && slot == SkillSlot.R) return skill.Mp + 2; // 云霄之巅
        if (heroId == 6 && branch == 2 && slot == SkillSlot.E) return skill.Mp + 2; // 星月奇迹
        if (heroId == 9 && branch == 3) return Math.Max(0, skill.Mp - 2);           // 郑心予全部技能
        return skill.Mp;
    }

    /// <summary>奕阳屠杀之风提供的魔法伤害加成（E 生效期间：普通 3、结晶3 为 6）。</summary>
    public static int MagicBonus(int branch, bool slaughterWindActive) =>
        !slaughterWindActive ? 0 : branch == 3 ? 6 : 3;

    /// <summary>当前分支下的技能描述文本（未激活结晶之力时直接使用基础描述）。</summary>
    public static string Describe(int heroId, int branch, SkillSlot slot, SkillDefinition skill, int magicBonus = 0)
    {
        string baseText = StripCrystalNotes(skill.Describe);

        if (heroId == 1)
        {
            if (slot == SkillSlot.Q)
            {
                string note = branch == 2 ? "\n已激活结晶之力：必定生效（100%）。" : "";
                return "从0～9中抽取幸运数字。\n" +
                       "若该数字小于或等于对方当前生命值的个位数，那么对对方造成灼烧，" +
                       $"每回合造成{5 + magicBonus}点魔法伤害，持续3回合。\n" +
                       $"该效果影响的回合数可以叠加。{note}";
            }
            if (slot == SkillSlot.W)
            {
                return "从0～9中抽取幸运数字。\n" +
                       "若该数字小于或等于你的行动力的个位数，" +
                       $"那么对对方造成{10 + magicBonus}点魔法伤害。";
            }
            if (slot == SkillSlot.E && branch == 3)
            {
                return "从0～9中抽取幸运数字。\n" +
                       "若该数字小于或等于你的当前生命值的个位数，那么使烈日之箭和暗影之刺获得6点魔法伤害加成，" +
                       "并提高你2点行动力，持续4回合。\n" +
                       "该效果影响的回合数可以叠加。\n" +
                       "已激活结晶之力：魔法伤害加成由3点提升至6点。";
            }
            return baseText;
        }

        return (heroId, branch, slot) switch
        {
            (6, 1, SkillSlot.R) =>
                "无视行动力对对方造成10点魔法伤害，下2回合你提升6点攻击力和2点行动力。\n" +
                "已激活结晶之力：额外提升2点攻击力与2点行动力（魔法消耗 +2）。",
            (6, 2, SkillSlot.E) =>
                "对对方造成14点魔法伤害。\n" +
                "已激活结晶之力：魔法伤害 +6 且无视行动力（魔法消耗 +2）。",
            (6, 3, SkillSlot.Q) =>
                "提高30%技能伤害，持续3回合。\n" +
                "该效果影响的回合数可叠加。\n" +
                "已激活结晶之力：魔法穿透变为伤害增强。",
            (9, 1, SkillSlot.W) =>
                "造成对方12点魔法伤害。\n" +
                "已激活结晶之力：去除单数回合使用限制。",
            (9, 2, SkillSlot.W) =>
                "造成对方20点魔法伤害。（仅单数回合可以使用）\n" +
                "已激活结晶之力：魔法伤害 +8。",
            (9, 3, _) => baseText + "\n已激活结晶之力：魔法消耗减少2点。",
            (11, 1, SkillSlot.E) =>
                "下一次普通攻击造成伤害时会使得你回复5点生命值并造成额外的9点魔法伤害。不可叠加。\n" +
                "已激活结晶之力：生命回复 +2、魔法伤害 +3。",
            (11, 3, SkillSlot.Q) =>
                "增加80%闪避普通攻击（在伤害结算前，闪避该攻击）的概率并提升2点魔法防御，持续3回合。\n" +
                "该技能无视行动力且效果可叠加。\n" +
                "已激活结晶之力：持续回合 +1 且回合数允许叠加。",
            _ => baseText,
        };
    }

    /// <summary>技能按钮 tooltip：激活结晶之力后使用强化版文本与调整后的魔法消耗。</summary>
    public static string Tooltip(int heroId, int branch, bool crystalActive, SkillSlot slot, SkillDefinition skill, int magicBonus = 0)
    {
        int mp = crystalActive ? MpCost(heroId, branch, slot, skill) : skill.Mp;
        string desc = crystalActive ? Describe(heroId, branch, slot, skill, magicBonus) : skill.Describe;
        return UiHelpers.Wrap($"{skill.Name}（魔法消耗 {mp}）\n{desc}");
    }

    /// <summary>去掉基础描述中「【激活结晶之力】…」及其后续行（未选该分支或已按分支改写时不再显示）。</summary>
    private static string StripCrystalNotes(string describe)
    {
        int idx = describe.IndexOf("【激活结晶之力】", StringComparison.Ordinal);
        if (idx < 0) return describe;
        string head = describe[..idx].TrimEnd();
        return head.Length == 0 ? describe : head;
    }
}
