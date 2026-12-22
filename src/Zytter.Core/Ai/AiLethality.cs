using Zytter.Core.Battle;
using Zytter.Core.Data;
using Zytter.Core.Heroes;
using Zytter.Core.Rules;
using Zytter.Core.Skills;

namespace Zytter.Core.Ai;

/// <summary>斩杀线威胁等级（对应 AI 斩杀线模型：绝对斩杀线 / 高危线 / 安全线）。</summary>
public enum LethalityLevel
{
    Safe,
    Warning,
    Lethal,
}

/// <summary>
/// 斩杀线评估结果。
/// EstimatedDamage = 对手本回合（商店阶段为下一回合）最痛的一手行动 + 场上已生效的持续伤害（灼烧等）的预计扣血量；
/// 已计入装备被动（二阶红月/紫月）、我方护甲/魔抗/减伤/闪避/禁卫军/冰之羽翼/时光沙漏与概率技能期望。
/// </summary>
public sealed record LethalityAssessment(
    LethalityLevel Level,
    double EstimatedDamage,
    double CurrentHp,
    double MagicThreat,
    double PhysicalThreat,
    bool EnemyActsFirst,
    bool ControlThreat,
    bool MagicDominant,
    bool HighMagicResistance,
    double KillChance,
    string Summary)
{
    public double Ratio => CurrentHp > 0 ? EstimatedDamage / CurrentHp : 0;
    public bool IsSafe => Level == LethalityLevel.Safe;
}

/// <summary>
/// AI 斩杀线模型：每次行动/商店前评估「对手本回合/下回合能否斩杀我」。
/// - 绝对斩杀线：预计伤害 ≥ 当前生命 → 禁止叠层，优先保命/控制/防御装/回复；
/// - 高危线：预计伤害 ≥ 70% 当前生命 → 可补防御/控制，不启动长线叠层；
/// - 安全线：预计伤害 &lt; 70% 当前生命 → 才允许叠层或全输出。
/// 所有估算均为纯函数读取，不改变对局状态。
/// </summary>
public static class AiLethality
{
    private readonly record struct Hit(
        bool IsBasic,
        double RawPhysical,
        int MagicBase,
        double TrueDamage,
        bool SwordDanceHalf,
        bool EquipmentPassive,
        bool TriggerPassive)
    {
        public static Hit Physical(double raw, bool basic = false, bool half = false) =>
            new(basic, raw, 0, 0, half, false, true);

        public static Hit Magic(int baseDamage, bool equipmentPassive = false) =>
            new(false, 0, baseDamage, 0, false, equipmentPassive, !equipmentPassive);

        public static Hit True(double damage) =>
            new(false, 0, 0, damage, false, false, false);
    }

    private readonly record struct EvalResult(double Physical, double Magical, double True)
    {
        public double Total => Physical + Magical + True;

        public EvalResult Scale(double f) => new(Physical * f, Magical * f, True * f);

        public static EvalResult Add(EvalResult a, EvalResult b) =>
            new(a.Physical + b.Physical, a.Magical + b.Magical, a.True + b.True);
    }

    /// <summary>评估对手对本方当前英雄的斩杀威胁。</summary>
    /// <param name="forShop">商店阶段：按即将开始的下回合（NextRound、对手登场回合数 +1）评估。</param>
    /// <param name="ignoreDefenderEquipment">
    /// true 时评估忽略我方（受击方）穿戴装备提供的护甲/魔抗/坚韧盾减伤等加成。
    /// 用于装备排序/换装决策：避免“穿上斗篷→威胁降级→想换输出→卸下斗篷→威胁升级→又想换斗篷”的自反馈振荡。
    /// </param>
    public static LethalityAssessment Assess(BattleSession session, BattleSide mySide, bool forShop = false, bool ignoreDefenderEquipment = false)
    {
        var me = session.Player(mySide).Current;
        var enemy = session.Opponent(mySide).Current;
        var enemyProfile = enemy is not null
            ? AiDraftStrategy.Profile(session.Catalog, enemy.Hero.Id)
            : null;
        bool controlThreat = EnemyControlThreat(session, mySide);

        if (me is null || enemy is null || me.IsDead || enemy.IsDead)
        {
            return new LethalityAssessment(
                LethalityLevel.Safe, 0, me?.Stats.Hp ?? 0, 0, 0, false, controlThreat,
                enemyProfile is not null && enemyProfile.Magical >= enemyProfile.Physical,
                enemy is not null && StatsResolver.MagicDefense(session, enemy) >= 3,
                0, "无有效对手");
        }

        bool shop = forShop || session.Phase == BattlePhase.Shop;
        int effectiveRound = shop ? Math.Max(1, session.NextRound) : Math.Max(1, session.Round);
        int enemyHeroTime = enemy.HeroTime + (shop ? 1 : 0);

        double myAp = StatsResolver.ActionPower(session, me);
        if (ignoreDefenderEquipment)
            myAp = Math.Max(0, myAp - me.Equipment.StatBonuses.Xdl);
        double enemyAp = StatsResolver.ActionPower(session, enemy);
        bool enemyPriority = EnemyHasPrioritySkill(session, enemy, enemyHeroTime, effectiveRound);
        var tieFirst = effectiveRound % 2 == 1 ? BattleSide.A : BattleSide.B;
        bool enemyFirst = enemyPriority
                          || enemyAp > myAp
                          || (Math.Abs(enemyAp - myAp) < 0.0001 && enemy.Side == tieFirst);

        var burst = EstimateBurst(session, enemy, me, effectiveRound, enemyHeroTime, out double killChance, ignoreDefenderEquipment);

        // 场上已生效的持续伤害（灼烧）：每回合末结算一次（无论对手本回合能否行动）
        var burn = EvalResultZero;
        if (me.State.GetValueOrDefault("burn_stacks") > 0 && !me.IsDead)
        {
            double bonus = enemy.GetSkill(SkillSlot.E)?.GetState("magic_bonus") ?? 0;
            burn = EvaluateHits(session, enemy, me, new[] { Hit.Magic((int)Math.Round(5 + bonus)) }, ignoreDefenderEquipment);
        }

        var total = EvalResult.Add(burst, burn);
        double estimated = total.Total;
        double hp = Math.Max(1, me.Stats.Hp);

        // 斩杀线分级（对手概率技能已按期望折算；若对手魔王怒斩杀概率本身较高，额外计入期望值）
        double killExpected = killChance * hp;
        double effectiveDamage = estimated + killExpected;
        LethalityLevel level = effectiveDamage >= hp
            ? LethalityLevel.Lethal
            : effectiveDamage >= hp * 0.7
                ? LethalityLevel.Warning
                : LethalityLevel.Safe;

        double magic = total.Magical + total.True;
        double physical = total.Physical;
        bool profileMagicDominant = enemyProfile is not null
            ? enemyProfile.Magical >= enemyProfile.Physical
            : true;
        // 装备排序模式（ignoreDefenderEquipment）按敌方英雄伤害画像判定物理/魔法体系：
        // 不受我方换装（护甲/魔抗）影响，避免 MagicDominant 随穿脱翻转形成换装振荡。
        bool magicDominant = ignoreDefenderEquipment
            ? profileMagicDominant
            : (magic + physical > 0.01 ? magic >= physical : profileMagicDominant);
        bool highMr = StatsResolver.MagicDefense(session, enemy) >= 3;

        string threatName = enemy.Hero.Name;
        string summary = $"{threatName} 预计 {Math.Round(effectiveDamage)} 伤害（物 {Math.Round(physical)} / 魔 {Math.Round(magic)}），我方 HP {me.Stats.Hp}";

        return new LethalityAssessment(
            level, effectiveDamage, hp, magic, physical, enemyFirst, controlThreat,
            magicDominant, highMr, killChance, summary);
    }

    /// <summary>对手阵容（当前及后备）是否带有强控威胁：张可汐/张枫/谢悠涵。</summary>
    public static bool EnemyControlThreat(BattleSession session, BattleSide mySide)
    {
        var enemyPlayer = session.Opponent(mySide);
        for (int i = enemyPlayer.RosterIndex; i < enemyPlayer.Roster.Count; i++)
        {
            var profile = AiDraftStrategy.Profile(session.Catalog, enemyPlayer.Roster[i].Id);
            if (profile.Control >= 0.65)
                return true;
        }
        return false;
    }

    /// <summary>我方本回合是否能用一手行动（含概率技能期望）击杀对手当前英雄。</summary>
    public static bool CanKillThisRound(BattleSession session, BattleSide mySide)
    {
        var me = session.Player(mySide).Current;
        var enemy = session.Opponent(mySide).Current;
        if (me is null || enemy is null || me.IsDead || enemy.IsDead) return false;
        int round = Math.Max(1, session.Round);
        var burst = EstimateBurst(session, me, enemy, round, me.HeroTime, out _);
        return burst.Total >= enemy.Stats.Hp;
    }

    private static readonly EvalResult EvalResultZero = new(0, 0, 0);

    /// <summary>估算进攻方本回合能打出的最高伤害（一手行动；狂怒/暴怒/剑舞等连击按多段结算）。</summary>
    private static EvalResult EstimateBurst(
        BattleSession session, Combatant enemy, Combatant me, int round, int heroTime, out double killChance,
        bool ignoreDefenderEquipment = false)
    {
        killChance = 0;
        if (enemy.IsDead || me.IsDead) return EvalResultZero;

        // 被控制/战斗不能时无法行动（仍可被队友技能/装备影响，但本回合不能出手）
        bool canAct = enemy.Status.CanAct();
        bool canCast = enemy.Status.CanCast();
        bool canBasic = enemy.Status.CanBasicAttack();

        var best = EvalResultZero;
        void Consider(EvalResult r, double probability = 1.0)
        {
            var scaled = r.Scale(probability);
            if (scaled.Total > best.Total)
                best = scaled;
        }

        int mp = enemy.Stats.Mp;
        int Cost(SkillSlot slot) => enemy.GetSkill(slot)?.Definition.Mp ?? int.MaxValue;
        bool Has(SkillSlot slot) => enemy.GetSkill(slot) is not null;

        // 普攻（含苏璟静光炽剑追加魔法伤害）
        if (canBasic)
        {
            var hits = new List<Hit>
            {
                Hit.Physical(PhysicalRaw(session, enemy, me, ignoreDefenderEquipment: ignoreDefenderEquipment), basic: true),
            };
            if (enemy.Hero.Id == 11 && enemy.Buffs.Has("light_sword"))
            {
                bool crystal1 = enemy.CrystalActive && enemy.CrystalBranch == 1;
                hits.Add(Hit.Magic(crystal1 ? 9 : 6));
            }
            Consider(EvaluateHits(session, enemy, me, hits, ignoreDefenderEquipment));
        }

        if (!canAct)
            return best;

        bool? isCrystal1 = enemy.CrystalActive && enemy.CrystalBranch == 1;
        bool crystal2 = enemy.CrystalActive && enemy.CrystalBranch == 2;

        switch (enemy.Hero.Id)
        {
            case 1: // 奕阳：烈日之箭（概率灼烧）/ 暗影之刺（概率魔法伤害）
            {
                double bonus = enemy.GetSkill(SkillSlot.E)?.GetState("magic_bonus") ?? 0;
                if (canCast && Has(SkillSlot.Q) && mp >= Cost(SkillSlot.Q))
                {
                    double chance = crystal2 ? 1.0 : (Digit(me.Stats.Hp) + 1) / 10.0;
                    bool burnActive = me.State.GetValueOrDefault("burn_stacks") > 0;
                    if (!burnActive)
                        Consider(EvaluateHits(session, enemy, me, new[] { Hit.Magic((int)Math.Round(5 + bonus)) }, ignoreDefenderEquipment), chance);
                }
                if (canCast && Has(SkillSlot.W) && mp >= Cost(SkillSlot.W) && !me.Buffs.Has("hourglass"))
                {
                    double chance = (SkillHelpers.ActionPowerDigit(StatsResolver.ActionPower(session, enemy)) + 1) / 10.0;
                    Consider(EvaluateHits(session, enemy, me, new[] { Hit.Magic((int)(10 + bonus)) }, ignoreDefenderEquipment), chance);
                }
                break;
            }

            case 2: // 刘晓释：魔王怒概率秒杀（无视一切防御与免疫）
            {
                if (canCast && Has(SkillSlot.E) && mp >= Cost(SkillSlot.E))
                {
                    double chance = (enemy.GetSkill(SkillSlot.E)?.GetState("kill_chance", 10) ?? 10) / 100.0;
                    killChance = Math.Clamp(chance, 0, 1);
                    Consider(EvaluateHits(session, enemy, me, new[] { Hit.True(me.Stats.Hp) }, ignoreDefenderEquipment), killChance);
                }
                break;
            }

            case 3: // 杨圣诺：新星冲刺（魔法伤害 + 下回合偷甲）
            {
                if (canCast && Has(SkillSlot.Q) && mp >= Cost(SkillSlot.Q))
                    Consider(EvaluateHits(session, enemy, me, new[] { Hit.Magic(7) }, ignoreDefenderEquipment));
                break;
            }

            case 4: // 罗天杰：暴怒（+4 攻普攻）/ 断骨剑（物理技能）
            {
                if (canCast && Has(SkillSlot.Q) && mp >= Cost(SkillSlot.Q))
                {
                    double raw = PhysicalRaw(session, enemy, me, extraAtk: 4, ignoreDefenderEquipment: ignoreDefenderEquipment);
                    Consider(EvaluateHits(session, enemy, me, new[] { Hit.Physical(raw, basic: true) }, ignoreDefenderEquipment));
                }
                if (canCast && Has(SkillSlot.E) && mp >= Cost(SkillSlot.E) && heroTime >= 2 && enemy.Stats.Hp > 7)
                {
                    double atk = StatsResolver.Attack(session, enemy);
                    double myDef = StatsResolver.Defense(session, me);
                    if (ignoreDefenderEquipment) myDef -= me.Equipment.StatBonuses.Def;
                    double reducedDef = Math.Round(myDef * (1 - StatsResolver.ArmorPenetration(session, enemy)));
                    int raw = Math.Max(0, (int)Math.Round(3 * (atk - reducedDef) - reducedDef));
                    Consider(EvaluateHits(session, enemy, me, new[] { Hit.Physical(raw) }, ignoreDefenderEquipment));
                }
                break;
            }

            case 5: // 张枫：一秒十三刀（攻击力等值魔伤）/ 审判之斩（已损失生命 80% 魔伤）
            {
                if (canCast && Has(SkillSlot.Q) && mp >= Cost(SkillSlot.Q))
                {
                    int baseDamage = (int)Math.Round(StatsResolver.Attack(session, enemy));
                    Consider(EvaluateHits(session, enemy, me, new[] { Hit.Magic(baseDamage) }, ignoreDefenderEquipment));
                }
                if (canCast && Has(SkillSlot.E) && mp >= Cost(SkillSlot.E))
                {
                    int lost = Math.Max(0, me.Stats.MaxHp - me.Stats.Hp);
                    int baseDamage = (int)Math.Round(0.8 * lost);
                    Consider(EvaluateHits(session, enemy, me, new[] { Hit.Magic(baseDamage) }, ignoreDefenderEquipment));
                }
                break;
            }

            case 6: // 郈与却：星月奇迹（结晶2 14 伤）/ 云霄之巅
            {
                if (canCast && Has(SkillSlot.E) && mp >= Cost(SkillSlot.E))
                    Consider(EvaluateHits(session, enemy, me, new[] { Hit.Magic(crystal2 ? 14 : 8) }, ignoreDefenderEquipment));
                if (canCast && Has(SkillSlot.R) && mp >= Cost(SkillSlot.R))
                    Consider(EvaluateHits(session, enemy, me, new[] { Hit.Magic(10) }, ignoreDefenderEquipment));
                break;
            }

            case 7: // 谢悠涵：天圆地方（10 魔伤）/ 洁净之灵（双数回合真实伤害）
            {
                if (canCast && Has(SkillSlot.W) && mp >= Cost(SkillSlot.W))
                    Consider(EvaluateHits(session, enemy, me, new[] { Hit.Magic(10) }, ignoreDefenderEquipment));
                if (canCast && Has(SkillSlot.Q) && round % 2 == 0)
                {
                    int purity = (int)(enemy.GetSkill(SkillSlot.Q)?.GetState("purity") ?? 0);
                    if (purity >= 1 && mp >= purity)
                        Consider(EvaluateHits(session, enemy, me, new[] { Hit.True(purity) }, ignoreDefenderEquipment));
                }
                break;
            }

            case 8: // 张可汐：冰雪十字（成长加伤）/ 汐之抉择（1/3 造成 8+成长2 魔法伤害）
            {
                if (canCast && Has(SkillSlot.Q) && mp >= Cost(SkillSlot.Q))
                {
                    double bonus = enemy.GetSkill(SkillSlot.Q)?.GetState("bonus") ?? 0;
                    int tide = enemy.Buffs.Has("tide_choice_q") ? 4 : 0;
                    Consider(EvaluateHits(session, enemy, me, new[] { Hit.Magic((int)(4 + bonus + tide)) }, ignoreDefenderEquipment));
                }
                if (canCast && Has(SkillSlot.E) && mp >= Cost(SkillSlot.E) && heroTime >= 3)
                {
                    double bonus2 = enemy.GetSkill(SkillSlot.E)?.GetState("bonus2") ?? 0;
                    Consider(EvaluateHits(session, enemy, me, new[] { Hit.Magic((int)(8 + bonus2)) }, ignoreDefenderEquipment), 1.0 / 3.0);
                }
                break;
            }

            case 9: // 郑心予：流星（单数回合 / 结晶1 解锁；结晶2 20 伤）
            {
                bool meteorAllowed = round % 2 == 1 || isCrystal1 == true;
                if (meteorAllowed && canCast && Has(SkillSlot.W) && mp >= Cost(SkillSlot.W))
                    Consider(EvaluateHits(session, enemy, me, new[] { Hit.Magic(crystal2 ? 20 : 12) }, ignoreDefenderEquipment));
                break;
            }

            case 10: // 刘珂明：剑舞（两次普攻）/ 月光剑（45% 最大生命物理伤害）
            {
                if (canCast && Has(SkillSlot.Q) && mp >= Cost(SkillSlot.Q))
                {
                    double raw = PhysicalRaw(session, enemy, me, ignoreDefenderEquipment: ignoreDefenderEquipment);
                    Consider(EvaluateHits(session, enemy, me, new[]
                    {
                        Hit.Physical(raw, basic: true),
                        Hit.Physical(raw, basic: true, half: true),
                    }, ignoreDefenderEquipment));
                }
                if (canCast && Has(SkillSlot.W) && mp >= Cost(SkillSlot.W))
                {
                    double armorPen = StatsResolver.ArmorPenetration(session, enemy);
                    double def = StatsResolver.Defense(session, me);
                    if (ignoreDefenderEquipment) def -= me.Equipment.StatBonuses.Def;
                    double raw = Math.Max(0, Math.Round(me.Stats.MaxHp * 0.45 - (1 - armorPen) * def));
                    Consider(EvaluateHits(session, enemy, me, new[] { Hit.Physical(raw) }, ignoreDefenderEquipment));
                }
                break;
            }

            case 11: // 苏璟静：普攻已计（光炽剑追加已并入普攻候选）
                break;

            case 12: // 维多利娜：纯普攻（普攻候选已计）
                break;
        }

        return best;
    }

    private static EvalResult EvaluateHits(BattleSession session, Combatant attacker, Combatant defender, IReadOnlyList<Hit> hits, bool ignoreDefenderEquipment = false)
    {
        int guards = (int)(defender.GetSkill(SkillSlot.R)?.GetState("guards") ?? 0);
        bool hourglass = defender.Buffs.Has("hourglass");
        bool wings = defender.Buffs.Has("ice_wings");

        double physical = 0;
        double magical = 0;
        double trueDamage = 0;

        foreach (var hit in hits)
        {
            if (hit.RawPhysical > 0)
            {
                double d = hit.RawPhysical;
                double hitFactor = 1.0;
                if (hit.IsBasic)
                {
                    double dodge = defender.Buffs.Has("flash_plus") ? 0.8 : defender.Buffs.Has("flash") ? 0.6 : 0.0;
                    hitFactor = 1.0 - dodge;
                }

                if (wings)
                {
                    d = 0; // 冰之羽翼完全免疫物理伤害
                }
                else
                {
                    if (!ignoreDefenderEquipment && defender.Equipment.IsWorn(22)) d = Math.Round(d * 0.75);
                    if (defender.Buffs.Has("love_flower_user")) d = Math.Round(d * 0.2);
                    d = Math.Round(d * (1 - StatsResolver.PhysicalDamageReduction(session, defender)));
                    if (hit.SwordDanceHalf) d = Math.Round(d * 0.5);
                    d *= hitFactor;
                    if (!hit.EquipmentPassive && d > 0 && guards > 0)
                    {
                        guards--;
                        d = Math.Max(0, d - Math.Min(4, d));
                    }
                }
                if (hourglass) d = 0;
                physical += d;
                TriggerPassives(session, attacker, defender, hit, hitFactor, hourglass, ref magical, ignoreDefenderEquipment);
            }
            else if (hit.MagicBase > 0)
            {
                double d = MagicAfterResist(session, attacker, defender, hit.MagicBase, ignoreDefenderEquipment);
                if (!hit.EquipmentPassive && d > 0 && guards > 0)
                {
                    guards--;
                    d = Math.Max(0, d - Math.Min(4, d));
                }
                if (hourglass) d = 0;
                magical += d;
                TriggerPassives(session, attacker, defender, hit, 1.0, hourglass, ref magical, ignoreDefenderEquipment);
            }
            else if (hit.TrueDamage > 0)
            {
                trueDamage += hit.TrueDamage;
            }
        }

        return new EvalResult(physical, magical, trueDamage);
    }

    private static void TriggerPassives(
        BattleSession session, Combatant attacker, Combatant defender, Hit hit, double hitFactor, bool hourglass, ref double magical,
        bool ignoreDefenderEquipment = false)
    {
        if (hit.EquipmentPassive || !hit.TriggerPassive || hourglass) return;

        // 二阶红月：每次造成伤害附加对方最大生命 14% 魔法伤害（装备被动，禁卫军不抵挡）
        if (attacker.Equipment.IsWorn(27))
        {
            double baseDmg = Math.Round(defender.Stats.MaxHp * 0.14);
            magical += hitFactor * MagicAfterResist(session, attacker, defender, (int)baseDmg, ignoreDefenderEquipment);
        }
        // 紫月神杖：当回合结束阶段追加一次 4 点魔法伤害（装备被动）
        if (attacker.Equipment.IsWorn(13))
        {
            magical += hitFactor * MagicAfterResist(session, attacker, defender, 4, ignoreDefenderEquipment);
        }
    }

    /// <summary>魔法伤害结算（可忽略受击方装备魔抗，保证装备排序评估不受自身已穿防装反馈影响）。</summary>
    private static double MagicAfterResist(BattleSession session, Combatant attacker, Combatant defender, int baseDamage, bool ignoreDefenderEquipment)
    {
        if (!ignoreDefenderEquipment)
            return DamageCalculator.ComputeMagicDamage(session, attacker, defender, baseDamage);

        double magicPen = StatsResolver.MagicPenetration(session, attacker);
        double magicDef = StatsResolver.MagicDefense(session, defender) - defender.Equipment.StatBonuses.Adf;
        return Math.Max(0, Math.Round(baseDamage - Math.Round((1 - magicPen) * magicDef)));
    }

    /// <summary>普攻原始伤害（攻击力 − 折后护甲；未计闪避/减伤；含鹰角弓/临时攻击加成）。</summary>
    private static double PhysicalRaw(BattleSession session, Combatant attacker, Combatant defender, int extraAtk = 0, bool ignoreDefenderEquipment = false)
    {
        double atk = StatsResolver.Attack(session, attacker) + extraAtk;
        double myDef = StatsResolver.Defense(session, defender);
        if (ignoreDefenderEquipment) myDef -= defender.Equipment.StatBonuses.Def;
        double def = Math.Round(myDef * (1 - StatsResolver.ArmorPenetration(session, attacker)));
        double d = Math.Max(0, Math.Round(atk - def));
        if (attacker.Equipment.IsWorn(16)) d = Math.Round(d * 1.42);
        return d;
    }

    /// <summary>对手是否拥有无视行动力的先手技能且当前可用（谢悠涵 Q、郈与却 R/星月奇迹结晶2、苏璟静 Q）。</summary>
    private static bool EnemyHasPrioritySkill(BattleSession session, Combatant enemy, int heroTime, int round)
    {
        if (!enemy.Status.CanCast()) return false;
        int mp = enemy.Stats.Mp;
        int Cost(SkillSlot slot) => enemy.GetSkill(slot)?.Definition.Mp ?? int.MaxValue;
        bool Has(SkillSlot slot) => enemy.GetSkill(slot) is not null;

        return enemy.Hero.Id switch
        {
            6 => (Has(SkillSlot.R) && mp >= Cost(SkillSlot.R))
                 || (enemy.CrystalActive && enemy.CrystalBranch == 2 && Has(SkillSlot.E) && mp >= Cost(SkillSlot.E)),
            7 => Has(SkillSlot.Q) && mp >= (int)(enemy.GetSkill(SkillSlot.Q)?.GetState("purity") ?? 999),
            11 => Has(SkillSlot.Q) && mp >= Cost(SkillSlot.Q),
            _ => false,
        };
    }

    private static int Digit(int value) => Math.Abs(value) % 10;
}
