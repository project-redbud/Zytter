using Zytter.Core.Battle;
using Zytter.Core.Data;
using Zytter.Core.Heroes;
using Zytter.Core.Rules;
using Zytter.Core.Skills;

namespace Zytter.Core.Ai;

/// <summary>
/// 按原版 Java「图鉴攻略」设计的逐英雄 AI 行动决策表：
/// - 每个英雄有明确的技能优先级、回合/血量/蓝量/概率条件与基础攻击兜底
/// - 奕阳：按当前生命/行动力/敌方生命个位数计算幸运数字命中率；优先学生会的会徽 + 屠杀之风把行动力凑到 9
/// - 刘晓释：软输出走「Q 解锁上限 → 有 E 放 E、没 E 普攻」；对方输出强硬且走物理装则「有 W 放 W 叠层、没 W 普攻」
/// - 其余英雄均按攻略主玩法（连招顺序、条件、结晶分支）实现
/// 所有决策只读 BattleSession 并返回候选行动，具体命令由 AiDriver 提交并做规则回退。
/// </summary>
public static class AiHeroPolicy
{
    private const int StudentBadgeId = 25;

    // ==================== 行动候选入口 ====================

    public static IReadOnlyList<PlayerAction> BuildActionCandidates(BattleSession session, BattleSide side)
    {
        var player = session.Player(side);
        var me = player.Current;
        if (me is null || me.IsDead)
            return new PlayerAction[] { new SkipAction() };

        // 完全行动不能 / 行动受限：本轮不能行动（由状态机自动跳过）
        if (me.Status.Has(CombatStatus.Incapacitated) || me.Status.Has(CombatStatus.Limited))
            return new PlayerAction[] { new SkipAction() };

        // 战斗不能：不能普攻与使用技能，但仍可使用消耗品（回复/补蓝）或放弃行动
        if (me.Status.Has(CombatStatus.Pacified))
        {
            var pacified = new List<PlayerAction>();
            AddEmergencyHeal(player, me, pacified);
            AddManaFiller(session, player, me, pacified);
            pacified.Add(new SkipAction());
            return pacified;
        }

        var enemy = session.Opponent(side).Current;
        var list = new List<PlayerAction>();

        // 通用：低血先喝药（大回复药优先）
        AddEmergencyHeal(player, me, list);

        if (enemy is not null && !enemy.IsDead)
        {
            switch (me.Hero.Id)
            {
                case 1: PlanYiYang(session, side, me, enemy, list); break;
                case 2: PlanLiuXiaoShi(session, side, me, enemy, list); break;
                case 3: PlanYangShengNuo(session, side, me, enemy, list); break;
                case 4: PlanLuoTianJie(session, side, me, enemy, list); break;
                case 5: PlanZhangFeng(session, side, me, enemy, list); break;
                case 6: PlanHouYuQue(session, side, me, enemy, list); break;
                case 7: PlanXieYouHan(session, side, me, enemy, list); break;
                case 8: PlanZhangKeXi(session, side, me, enemy, list); break;
                case 9: PlanZhengXinYu(session, side, me, enemy, list); break;
                case 10: PlanLiuKeMing(session, side, me, enemy, list); break;
                case 11: PlanSuJingJing(session, side, me, enemy, list); break;
                case 12: PlanWeiDuoLiNa(session, side, me, enemy, list); break;
            }
        }

        // 蓝量见底、关键技能放不出时，用道具盒里的魔力填充剂补蓝（排在英雄技能方案之后、普攻之前）
        AddManaFiller(session, player, me, list);

        bool forceSkip = list.Count > 0 && list[0] is SkipAction;
        bool enemyHourglass = enemy?.Buffs.Has("hourglass") == true;

        // 普攻兜底：敌方时光沙漏吸收伤害时不再普攻（避免白送反伤），由策略先做自身强化/控制
        if (!forceSkip && me.Status.CanBasicAttack() && enemy is not null && !enemy.IsDead
            && !enemyHourglass && list.OfType<BasicAttackAction>().Count() == 0)
        {
            list.Add(new BasicAttackAction());
        }

        if (!list.Any(a => a is SkipAction))
            list.Add(new SkipAction());
        return list;
    }

    /// <summary>结晶之力分支选择（按英雄攻略/装备路线；未激活或非结晶英雄返回 1 仅作兜底）。</summary>
    public static int ChooseCrystalBranch(BattleSession session, BattleSide side)
    {
        var me = session.Player(side).Current;
        if (me is null) return 1;
        return me.Hero.Id switch
        {
            1 => 2,  // 奕阳：烈日之箭 100% 生效，稳定叠灼烧（配合个位数生命弹出高伤）
            6 => me.Equipment.StatBonuses.Atk >= 4 ? 1 : 2, // 郈与却：物理装走云霄之巅；否则星月奇迹 14 伤 + 无视行动力
            9 => 2,  // 郑心予：流星 20 伤，单数回合爆发；双数回合留给心源/予恋
            11 => 2, // 苏璟静：基础攻击 +4 永久，强化光炽剑+裂缝+普攻连招
            _ => 1,
        };
    }

    // ==================== 各英雄决策表 ====================

    /// <summary>
    /// 奕阳（概率论）：每回合比较「成功率 × 收益」与普攻的确定收益，择优行动（不再只赌 ≥50% 概率）：
    /// - 屠杀之风（E）：成功率 = 自身生命个位数 + 1；成功率 ≥70%、蓝量够后续连招且敌方非一击可杀时优先补，
    ///   成功后魔法伤害 +3、行动力 +2（配学生会的会徽行动力 7 → 9，暗影之刺必中）。
    /// - 烈日之箭（Q）：成功率 = 对方生命个位数 + 1，结晶 2 后 100% 命中；命中后接 3 回合灼烧（每跳 5+加成）。
    /// - 暗影之刺（W）：成功率 = 行动力个位数 + 1；命中造成 10+加成 魔法伤害。
    /// - 技能期望都不如普攻时果断普攻，避免整局只掷骰子、零输出。
    /// </summary>
    private static void PlanYiYang(BattleSession session, BattleSide side, Combatant me, Combatant enemy, List<PlayerAction> list)
    {
        bool enemyHourglass = enemy.Buffs.Has("hourglass");
        int enemyHpDigit = Digit(enemy.Stats.Hp);
        int myHpDigit = Digit(me.Stats.Hp);
        double ap = StatsResolver.ActionPower(session, me);
        int apDigit = SkillHelpers.ActionPowerDigit(ap);

        bool crystal2 = me.CrystalActive && me.CrystalBranch == 2;
        double qChance = crystal2 ? 1.0 : (enemyHpDigit + 1) / 10.0;
        double eChance = (myHpDigit + 1) / 10.0;
        double wChance = (apDigit + 1) / 10.0;

        bool hasWind = me.Buffs.Has("slaughter_wind");
        int windRounds = me.Buffs.Get("slaughter_wind")?.RemainingRounds ?? 0;

        int mp = me.Stats.Mp;
        int eCost = me.GetSkill(SkillSlot.E)?.Definition.Mp ?? 5;
        int qCost = me.GetSkill(SkillSlot.Q)?.Definition.Mp ?? 5;
        int wCost = me.GetSkill(SkillSlot.W)?.Definition.Mp ?? 5;

        // 敌方时光沙漏：伤害会被沙漏吸收，只做自身强化或跳过
        if (enemyHourglass)
        {
            if (!hasWind && eChance >= 0.5 && TryAddSkill(list, session, me, SkillSlot.E))
                return;
            list.Add(new SkipAction());
            return;
        }

        double bonus = me.GetSkill(SkillSlot.E)?.GetState("magic_bonus") ?? 0;
        double basicExpected = ExpectedPhysicalDamage(session, enemy, BasicAttackRawDamage(session, me, enemy), dodgedByBasic: true);
        double burnTick = DamageCalculator.ComputeMagicDamage(session, me, enemy, (int)(5 + bonus));
        double wDmg = DamageCalculator.ComputeMagicDamage(session, me, enemy, (int)(10 + bonus));

        // 屠杀之风：成功率 ≥70%、蓝量富余（留出后续技能消耗）、敌方不是普攻+灼烧就能收掉时先补；
        // 斩杀线高危/致命时不再赌层数（先控/保命/打伤害）
        bool safeToScale = AiLethality.Assess(session, side).Level == LethalityLevel.Safe;
        bool eDue = !hasWind || (windRounds <= 1 && eChance >= 0.8);
        bool eWorth = eDue && eChance >= 0.7 && safeToScale && me.Status.CanCast() && mp >= eCost + 5
                      && enemy.Stats.Hp > basicExpected + burnTick;
        if (eWorth && TryAddSkill(list, session, me, SkillSlot.E))
            return;

        // 攻击技能期望：Q 命中后本回合结算即触发首跳灼烧，共 3 跳；W 为单次魔法伤害
        double qValue = qChance * Math.Min(enemy.Stats.Hp, 3 * burnTick);
        double wValue = wChance * Math.Min(enemy.Stats.Hp, wDmg);
        bool canCast = me.Status.CanCast();

        SkillSlot? bestSlot = null;
        double bestValue = double.NegativeInfinity;
        if (canCast && mp >= qCost && qValue > bestValue)
        {
            bestSlot = SkillSlot.Q;
            bestValue = qValue;
        }
        if (canCast && mp >= wCost && wValue > bestValue)
        {
            bestSlot = SkillSlot.W;
            bestValue = wValue;
        }
        if (bestSlot is { } slot && bestValue >= basicExpected && TryAddSkill(list, session, me, slot))
            return;
        // 其余情况交给普攻兜底
    }

    /// <summary>
    /// 刘晓释：
    /// - 解放真名路线（对方输出强硬 + 有物理装储备/待购物理装）：有 W 放 W 无限叠层，没 W 普攻（不浪费回合按 Q 抬高 W 蓝耗）
    /// - 秒杀路线（对方软输出）：先用 Q 解锁魔法上限/回蓝，之后有 E 放 E（失败叠概率），没 E 普攻；蓝量富余时继续 Q 扩上限
    /// </summary>
    private static void PlanLiuXiaoShi(BattleSession session, BattleSide side, Combatant me, Combatant enemy, List<PlayerAction> list)
    {
        int mp = me.Stats.Mp;
        int wCost = me.GetSkill(SkillSlot.W)?.Definition.Mp ?? 3;
        int eCost = me.GetSkill(SkillSlot.E)?.Definition.Mp ?? 4;
        int qCost = me.GetSkill(SkillSlot.Q)?.Definition.Mp ?? 2;

        bool hardEnemy = IsEnemyHardThreat(session, enemy);
        bool physicalReserve = HasPhysicalAttackGear(session, side, me) || session.Round <= 6;
        bool liberationRoute = me.Buffs.Has("liberation") || (hardEnemy && physicalReserve);

        // 斩杀线评估：高危/致命或残血时绝不再把全部蓝交给解放真名空过回合
        var threat = AiLethality.Assess(session, side);
        bool danger = threat.Level != LethalityLevel.Safe || me.Stats.Hp <= me.Stats.MaxHp * 0.5;

        if (liberationRoute && !danger)
        {
            int stacks = me.Buffs.Get("liberation")?.Stacks ?? 0;
            if (stacks < 3)
            {
                // 安全时解放真名路线：有 W 放 W（叠层上限 3，避免无尽叠层浪费进攻机会），没 W 普攻
                double basicExpected = ExpectedPhysicalDamage(session, enemy, BasicAttackRawDamage(session, me, enemy), dodgedByBasic: true);
                bool canFinish = me.Status.CanBasicAttack() && enemy.Stats.Hp <= basicExpected;
                if (!canFinish && mp >= wCost && TryAddSkill(list, session, me, SkillSlot.W))
                    return;
                return;
            }
            // 叠层已够：转为界限突破 + 魔王怒收尾
        }

        if (liberationRoute && danger)
        {
            // 预计被斩杀/残血：留蓝给魔王怒/保命；蓝上限不足 4 先用 Q 界限突破，能放魔王怒就赌秒杀，否则普攻
            int killCost = me.GetSkill(SkillSlot.E)?.Definition.Mp ?? 4;
            if (me.Stats.MaxMp < killCost && mp >= qCost && TryAddSkill(list, session, me, SkillSlot.Q))
                return;
            if (mp >= killCost && TryAddSkill(list, session, me, SkillSlot.E))
                return;
            return;
        }

        // 秒杀路线：有 E 放 E（秒杀成功回满蓝，失败 +5%）
        if (mp >= eCost && TryAddSkill(list, session, me, SkillSlot.E))
            return;

        // Q 界限突破：解锁/扩大魔法上限与回蓝；不会推迟下一次 E 的时机（Q 的 +1 蓝与回蓝提升抵消）
        if (mp >= qCost && me.Stats.MaxMp < 6 && TryAddSkill(list, session, me, SkillSlot.Q))
            return;
    }

    /// <summary>杨圣诺：蓝够 10 先 W+Q 小爆发（星辰陨落减魔抗并追加新星冲刺）；否则在无偷甲/需要防身时 Q，主力普攻。</summary>
    private static void PlanYangShengNuo(BattleSession session, BattleSide side, Combatant me, Combatant enemy, List<PlayerAction> list)
    {
        if (enemy.Buffs.Has("hourglass")) return;

        int qCost = me.GetSkill(SkillSlot.Q)?.Definition.Mp ?? 5;
        int wCost = me.GetSkill(SkillSlot.W)?.Definition.Mp ?? 5;
        bool canChain = me.Status.CanCast()
                        && me.GetSkill(SkillSlot.W) is not null
                        && me.GetSkill(SkillSlot.Q) is not null
                        && me.Stats.Mp >= wCost + qCost;

        // 斩杀线高危/致命：不做无伤害的星辰陨落起手，直接 Q（偷甲给下回合防御 + 7 点伤害）或普攻保命
        var threat = AiLethality.Assess(session, side);
        if (threat.Level != LethalityLevel.Safe)
        {
            bool alreadyStealing = me.Buffs.Has("star_rush_steal");
            if (!alreadyStealing && me.Status.CanCast() && me.Stats.Mp >= qCost
                && TryAddSkill(list, session, me, SkillSlot.Q))
                return;
            return;
        }

        // 连招 W(星辰陨落)+Q(新星冲刺)：首次星辰陨落搭配新星冲刺的小爆发
        if (canChain)
        {
            list.Add(new CastSkillAction(SkillSlot.W, ChainQ: true));
            return;
        }

        // 蓝不够连招时：Q 可偷甲（下回合强化普攻并降低敌方护甲），也可作防御技能
        if (me.Status.CanCast() && me.Stats.Mp >= qCost)
        {
            // 偷甲仅在下个回合生效（Buff 存在即代表当前正处在偷甲回合），此时优先接普攻而非重复 Q
            bool stealing = me.Buffs.Has("star_rush_steal");
            bool defenseNeed = me.Stats.Hp <= me.Stats.MaxHp * 0.65;
            if (!stealing || defenseNeed)
                TryAddSkill(list, session, me, SkillSlot.Q);
        }
    }

    /// <summary>罗天杰：装备物理攻击加成 ≥7 后断骨剑才成形；暴怒强化普攻；闪现防普攻；低血/可击杀时优先普攻或暴怒。</summary>
    private static void PlanLuoTianJie(BattleSession session, BattleSide side, Combatant me, Combatant enemy, List<PlayerAction> list)
    {
        if (enemy.Buffs.Has("hourglass"))
        {
            if (!me.Buffs.Has("flash") && me.Status.CanCast() && me.Stats.Mp >= 2)
                TryAddSkill(list, session, me, SkillSlot.W);
            return;
        }

        int mp = me.Stats.Mp;
        int qCost = me.GetSkill(SkillSlot.Q)?.Definition.Mp ?? 3;
        int wCost = me.GetSkill(SkillSlot.W)?.Definition.Mp ?? 2;
        int eCost = me.GetSkill(SkillSlot.E)?.Definition.Mp ?? 5;

        double basicRaw = BasicAttackRawDamage(session, me, enemy);
        double basicExpected = ExpectedPhysicalDamage(session, enemy, basicRaw, dodgedByBasic: true);
        double qDmg = ExpectedPhysicalDamage(session, enemy, BasicAttackRawDamage(session, me, enemy, attackBonus: 4), dodgedByBasic: true);

        // 能直接打死：优先免费普攻，其次暴怒
        if (enemy.Stats.Hp <= basicExpected && me.Status.CanBasicAttack())
            return;
        if (enemy.Stats.Hp <= qDmg && mp >= qCost && TryAddSkill(list, session, me, SkillSlot.Q))
            return;

        bool eFormed = me.Equipment.StatBonuses.Atk >= 7;
        var threat = AiLethality.Assess(session, side);
        // 预计被斩杀时不要自损 7 血开断骨剑
        bool wantsBone = eFormed && me.HeroTime >= 2 && me.Stats.Hp > 14 && threat.Level != LethalityLevel.Lethal
                         && enemy.Stats.Hp > 2 && enemy.Stats.Hp > basicRaw + 1;
        if (wantsBone)
        {
            // 装备成形（攻击装 +7 以上）后为断骨剑攒蓝：蓝够就放（3 倍普攻且留 2 血收尾），
            // 蓝不够时不再用暴怒把蓝花光；仅在面对物理普攻且血量偏低时顺手补闪现防御
            if (mp >= eCost && TryAddSkill(list, session, me, SkillSlot.E))
                return;
            if (!me.Buffs.Has("flash") && mp >= wCost && IsEnemyPhysicalBasic(session, enemy)
                && me.Stats.Hp <= me.Stats.MaxHp * 0.7 && TryAddSkill(list, session, me, SkillSlot.W))
                return;
            return;
        }

        // 面对纯普攻且处于高危/低血时，闪现（60% 闪避普攻）优先于暴怒输出
        if (!me.Buffs.Has("flash") && mp >= wCost && IsEnemyPhysicalBasic(session, enemy)
            && (threat.Level != LethalityLevel.Safe || me.Stats.Hp <= me.Stats.MaxHp * 0.7)
            && TryAddSkill(list, session, me, SkillSlot.W))
            return;

        // 暴怒：+4 攻击并普攻，蓝够就用
        if (mp >= qCost && TryAddSkill(list, session, me, SkillSlot.Q))
            return;

        // 闪现：未生效且敌方偏普攻/物理，作为防御技能
        if (!me.Buffs.Has("flash") && mp >= wCost && IsEnemyPhysicalBasic(session, enemy)
            && TryAddSkill(list, session, me, SkillSlot.W))
            return;
    }

    /// <summary>张枫：蓝量留给审判之斩（斩杀已损失生命 80%），能普攻就普攻；危险时风之结界控场；冰羽敌方用一秒十三刀转魔法。</summary>
    private static void PlanZhangFeng(BattleSession session, BattleSide side, Combatant me, Combatant enemy, List<PlayerAction> list)
    {
        if (enemy.Buffs.Has("hourglass")) return;

        int mp = me.Stats.Mp;
        int qCost = me.GetSkill(SkillSlot.Q)?.Definition.Mp ?? 10;
        int wCost = me.GetSkill(SkillSlot.W)?.Definition.Mp ?? 10;
        int eCost = me.GetSkill(SkillSlot.E)?.Definition.Mp ?? 15;
        bool wPending = (me.GetSkill(SkillSlot.W)?.GetState("pending") ?? 0) > 0;

        double atk = StatsResolver.Attack(session, me);
        double basicExpected = ExpectedPhysicalDamage(session, enemy, BasicAttackRawDamage(session, me, enemy), dodgedByBasic: true);
        double qDmg = DamageCalculator.ComputeMagicDamage(session, me, enemy, (int)Math.Round(atk));
        int lost = Math.Max(0, enemy.Stats.MaxHp - enemy.Stats.Hp);
        double eDmg = lost > 0
            ? DamageCalculator.ComputeMagicDamage(session, me, enemy, (int)Math.Round(0.8 * lost))
            : 0;

        // 审判之斩：蓝够 15 且伤害优于普攻（斩杀已损失生命）时释放
        if (mp >= eCost && eDmg > 0 && eDmg >= basicExpected && TryAddSkill(list, session, me, SkillSlot.E))
            return;

        // 能普攻就不要一秒十三刀；仅在能收尾、敌方冰之羽翼免疫物理、或物理输出明显不如魔法时转换伤害类型
        bool qWorth = enemy.Stats.Hp <= qDmg
                      || enemy.Buffs.Has("ice_wings")
                      || (qDmg >= basicExpected * 1.8 && enemy.Stats.Hp > qDmg);
        if (mp >= qCost && qWorth && TryAddSkill(list, session, me, SkillSlot.Q))
            return;

        // 风之结界：蓝够且未挂起时，低血量/被压制时控场保命（连续控制要看情况）
        bool wUseful = !wPending && mp >= wCost && me.Stats.Hp <= me.Stats.MaxHp * 0.6
                       && !enemy.Buffs.Has("round_square") && !enemy.Buffs.Has("wind_barrier_stun")
                       && !enemy.Buffs.Has("wind_barrier_lim");
        if (wUseful && TryAddSkill(list, session, me, SkillSlot.W))
            return;
    }

    /// <summary>郈与却：基础连招 R→W→普攻；水晶优先星月奇迹（分支2）打 14 伤+无视行动力，物理路线才选云霄之巅（分支1）；Q 不用。</summary>
    private static void PlanHouYuQue(BattleSession session, BattleSide side, Combatant me, Combatant enemy, List<PlayerAction> list)
    {
        if (enemy.Buffs.Has("hourglass")) return;

        int mp = me.Stats.Mp;
        int wCost = me.GetSkill(SkillSlot.W)?.Definition.Mp ?? 5;
        int eCost = me.GetSkill(SkillSlot.E)?.Definition.Mp ?? 8;
        int rCost = me.GetSkill(SkillSlot.R)?.Definition.Mp ?? 10;
        // 攻略明确先入为主实用性不大，不纳入行动循环

        bool crystal1 = me.CrystalActive && me.CrystalBranch == 1;
        bool crystal2 = me.CrystalActive && me.CrystalBranch == 2;
        var threat = AiLethality.Assess(session, side);

        // 结晶分支2：星月奇迹 14 魔伤且无视行动力，成为主要输出
        if (crystal2 && mp >= eCost && TryAddSkill(list, session, me, SkillSlot.E))
            return;

        // 连招第一环：云霄之巅（10 魔伤 + 下 2 回合攻击提升）
        if (!me.Buffs.Has("cloud_top") && mp >= rCost && TryAddSkill(list, session, me, SkillSlot.R))
            return;

        // 连招第二环：强力剥削（削对方 4 护甲，放大后续普攻/物理伤害）；
        // 绝对斩杀线时不再花一手空过叠削甲，优先直接打伤害
        if (threat.Level != LethalityLevel.Lethal && !enemy.Buffs.Has("exploitation")
            && mp >= wCost && TryAddSkill(list, session, me, SkillSlot.W))
            return;

        // 结晶分支1（物理路线）：云霄之巅冷却好就继续打
        if (crystal1 && mp >= rCost && TryAddSkill(list, session, me, SkillSlot.R))
            return;

        // 常规：蓝够再打一发云霄/星月；否则普攻（此时敌人已被削甲且自身有攻击加成）
        if (mp >= rCost && TryAddSkill(list, session, me, SkillSlot.R))
            return;
        if (mp >= eCost && TryAddSkill(list, session, me, SkillSlot.E))
            return;
    }

    /// <summary>谢悠涵：单数回合 W 天圆地方（10 伤 + 下回合战斗不能）；双数回合 Q 洁净之灵打真实伤害；低血 E 沙漏保命。</summary>
    private static void PlanXieYouHan(BattleSession session, BattleSide side, Combatant me, Combatant enemy, List<PlayerAction> list)
    {
        int mp = me.Stats.Mp;
        int wCost = me.GetSkill(SkillSlot.W)?.Definition.Mp ?? 10;
        int eCost = me.GetSkill(SkillSlot.E)?.Definition.Mp ?? 15;
        var qSkill = me.GetSkill(SkillSlot.Q);
        int purity = (int)(qSkill?.GetState("purity") ?? 0);
        int qCost = qSkill?.Definition.Mp ?? 0;

        bool odd = session.Round % 2 == 1;

        // 时光沙漏：成型后低血/面对强硬输出时保命并反伤（被控会早破，但仍优于等死）
        bool hourglassActive = me.Buffs.Has("hourglass");
        var threat = AiLethality.Assess(session, side);
        bool sandNeeded = threat.Level == LethalityLevel.Lethal
                          || me.Stats.Hp <= me.Stats.MaxHp * 0.55
                          || (IsEnemyHardThreat(session, enemy) && me.Stats.Hp <= me.Stats.MaxHp * 0.75);
        if (!hourglassActive && me.HeroTime >= 3 && mp >= eCost && sandNeeded
            && TryAddSkill(list, session, me, SkillSlot.E))
            return;

        if (odd)
        {
            // 单数回合低血可用洁净之灵回合末回复（洁净点+4）
            if (me.Stats.Hp <= me.Stats.MaxHp * 0.5 && purity >= 1 && mp >= qCost
                && TryAddSkill(list, session, me, SkillSlot.Q))
                return;

            // 核心：天圆地方，下回合敌方战斗不能，自己双数回合接真实伤害
            if (mp >= wCost && TryAddSkill(list, session, me, SkillSlot.W))
                return;

            return;
        }

        // 双数回合：先放洁净之灵打真实伤害（无视护甲/魔抗/闪避）
        bool qFinish = purity >= 1 && enemy.Stats.Hp <= purity;
        bool evenQ = purity >= 2 || qFinish;
        if (evenQ && purity >= 1 && mp >= qCost && TryAddSkill(list, session, me, SkillSlot.Q))
            return;

        // 洁净点不足时仍可用 W 补伤害/控制下回合
        if (mp >= wCost && !enemy.Buffs.Has("round_square") && TryAddSkill(list, session, me, SkillSlot.W))
            return;

        if (purity >= 1 && mp >= qCost && TryAddSkill(list, session, me, SkillSlot.Q))
            return;
    }

    /// <summary>
    /// 张可汐：前两回合先 Q 后 W；第 3 回合起安全时才叠汐之抉择（永久成长）。
    /// 斩杀线高危/致命时不叠层：对物理先补冰之羽翼（物理免疫），再用冰雪十字控制；
    /// 敌方佩戴可用夜宴之声时连续 Q 消耗次数，E 留到夜宴耗尽且自身安全时。
    /// </summary>
    private static void PlanZhangKeXi(BattleSession session, BattleSide side, Combatant me, Combatant enemy, List<PlayerAction> list)
    {
        int mp = me.Stats.Mp;
        int qCost = me.GetSkill(SkillSlot.Q)?.Definition.Mp ?? 5;
        int wCost = me.GetSkill(SkillSlot.W)?.Definition.Mp ?? 5;
        int eCost = me.GetSkill(SkillSlot.E)?.Definition.Mp ?? 8;

        if (me.HeroTime <= 1)
        {
            if (mp >= qCost && TryAddSkill(list, session, me, SkillSlot.Q))
                return;
            if (mp >= wCost && TryAddSkill(list, session, me, SkillSlot.W))
                return;
            return;
        }

        if (me.HeroTime == 2)
        {
            // 第二回合按攻略补 W 冰之羽翼；但对方法术输出时物理免疫无收益，改为继续 Q 控场
            if (IsEnemyPhysicalBasic(session, enemy) && !me.Buffs.Has("ice_wings")
                && mp >= wCost && TryAddSkill(list, session, me, SkillSlot.W))
                return;
            if (mp >= qCost && TryAddSkill(list, session, me, SkillSlot.Q))
                return;
            if (!me.Buffs.Has("ice_wings") && mp >= wCost && TryAddSkill(list, session, me, SkillSlot.W))
                return;
            return;
        }

        bool wingsActive = me.Buffs.Has("ice_wings");
        bool physicalEnemy = IsEnemyPhysicalBasic(session, enemy);
        bool enemyBanquet = enemy.Equipment.IsWorn(26) && session.Opponent(side).NightBanquetUses < 3;

        // 斩杀线评估：高危/致命或自身残血时禁止无脑叠汐之抉择
        var threat = AiLethality.Assess(session, side);
        bool inDanger = threat.Level != LethalityLevel.Safe || me.Stats.Hp <= me.Stats.MaxHp * 0.5;
        if (inDanger)
        {
            // 对物理爆发：先补冰之羽翼（物理免疫）保命
            if (!wingsActive && physicalEnemy && mp >= wCost && TryAddSkill(list, session, me, SkillSlot.W))
                return;
            // 对法系/物理爆发：冰雪十字造成伤害并让对方下回合完全行动不能（打断节奏）
            if (mp >= qCost && TryAddSkill(list, session, me, SkillSlot.Q))
                return;
            if (!wingsActive && mp >= wCost && TryAddSkill(list, session, me, SkillSlot.W))
                return;
            return; // 其余交普攻兜底
        }

        // 敌方夜宴之声仍在生效：连续 Q 消耗其次数，不浪费回合叠 E
        if (enemyBanquet)
        {
            if (mp >= qCost && TryAddSkill(list, session, me, SkillSlot.Q))
                return;
            if (!wingsActive && physicalEnemy && mp >= wCost && TryAddSkill(list, session, me, SkillSlot.W))
                return;
            return;
        }

        // 安全时：物理系且羽翼断了、血量偏低先补羽翼保命
        if (!wingsActive && physicalEnemy && mp >= wCost && me.Stats.Hp <= me.Stats.MaxHp * 0.6
            && TryAddSkill(list, session, me, SkillSlot.W))
            return;

        // 汐之抉择：仅在安全回合叠永久成长（+2 冰雪十字/效果二伤害）
        if (me.HeroTime >= 3 && mp >= eCost && TryAddSkill(list, session, me, SkillSlot.E))
            return;

        // 冰雪十字：魔法伤害 + 下回合完全行动不能
        if (mp >= qCost && TryAddSkill(list, session, me, SkillSlot.Q))
            return;

        // 冰之羽翼：物理免疫 + 破碎回血，对物理系空档补
        if (!wingsActive && physicalEnemy && mp >= wCost && TryAddSkill(list, session, me, SkillSlot.W))
            return;
    }

    /// <summary>郑心予：单数回合必放流星；双数回合受伤放 R 心源神域、回蓝装成形后补 E 予恋之花；Q 礼赞通常不用。</summary>
    private static void PlanZhengXinYu(BattleSession session, BattleSide side, Combatant me, Combatant enemy, List<PlayerAction> list)
    {
        int mp = me.Stats.Mp;
        int wCost = me.GetSkill(SkillSlot.W)?.Definition.Mp ?? 9;
        int eCost = me.GetSkill(SkillSlot.E)?.Definition.Mp ?? 2;
        int rCost = me.GetSkill(SkillSlot.R)?.Definition.Mp ?? 12;
        bool odd = session.Round % 2 == 1;
        bool crystal1 = me.CrystalActive && me.CrystalBranch == 1;
        bool crystal2 = me.CrystalActive && me.CrystalBranch == 2;
        bool meteorAllowed = odd || crystal1;
        bool hourglass = enemy.Buffs.Has("hourglass");
        bool loveActive = me.Buffs.Has("love_flower_user") || enemy.Buffs.Has("love_flower_enemy");

        // 斩杀线致命：先开防御（物理爆发→予恋之花 80% 物减+封技；魔法/混合→心源神域回血），
        // 能靠流星直接收掉对方时才继续流星，避免残血硬打被秒
        var threat = AiLethality.Assess(session, side);
        if (threat.Level == LethalityLevel.Lethal)
        {
            bool physicalThreat = threat.PhysicalThreat >= threat.MagicThreat;
            if (physicalThreat && !loveActive && me.Status.CanCast() && mp >= eCost
                && TryAddSkill(list, session, me, SkillSlot.E))
                return;
            if (!me.Buffs.Has("heart_realm") && me.Status.CanCast() && mp >= rCost
                && TryAddSkill(list, session, me, SkillSlot.R))
                return;

            int meteorBase = crystal2 ? 20 : 12;
            bool meteorCanKill = meteorAllowed && mp >= wCost && !hourglass
                                 && enemy.Stats.Hp <= DamageCalculator.ComputeMagicDamage(session, me, enemy, meteorBase);
            if (meteorCanKill && TryAddSkill(list, session, me, SkillSlot.W))
                return;
            return; // 无可用保命手段则交给普攻兜底
        }

        // 流星（核心输出）：单数回合（或结晶1解除限制）蓝够就放
        if (meteorAllowed && mp >= wCost && !hourglass && TryAddSkill(list, session, me, SkillSlot.W))
            return;

        // 心源神域：双数回合/血量偏低时回复（当前蓝量越高回得越多；2 回合可叠加）
        bool injured = me.Stats.Hp <= me.Stats.MaxHp * 0.72;
        if (injured && mp >= rCost && TryAddSkill(list, session, me, SkillSlot.R))
            return;

        // 予恋之花：80% 物减 + 封对方技能；回蓝装成形（总回蓝 ≥6，抵消回合末不回蓝的副作用）才用
        bool regenFormed = StatsResolver.MpRegen(session, me) >= 6;
        if (!loveActive && regenFormed && mp >= eCost && TryAddSkill(list, session, me, SkillSlot.E))
            return;
    }

    /// <summary>刘珂明：敌方血充裕用月光剑（45% 最大生命物理伤害）；血少/护甲低且攻击高用剑舞两连普攻收尾。</summary>
    private static void PlanLiuKeMing(BattleSession session, BattleSide side, Combatant me, Combatant enemy, List<PlayerAction> list)
    {
        if (enemy.Buffs.Has("hourglass")) return;

        // 冰之羽翼完全免疫物理：不必用物理技能喂羽翼
        if (enemy.Buffs.Has("ice_wings"))
        {
            list.Add(new SkipAction());
            return;
        }

        int mp = me.Stats.Mp;
        int qCost = me.GetSkill(SkillSlot.Q)?.Definition.Mp ?? 6;
        int wCost = me.GetSkill(SkillSlot.W)?.Definition.Mp ?? 6;
        if (mp < Math.Min(qCost, wCost)) return;

        double atk = StatsResolver.Attack(session, me);
        double def = Math.Round(StatsResolver.Defense(session, enemy) * (1 - StatsResolver.ArmorPenetration(session, me)));
        double basicRaw = Math.Max(0, Math.Round(atk - def));
        if (me.Equipment.IsWorn(16)) basicRaw = Math.Round(basicRaw * 1.42);
        double basicExpected = ExpectedPhysicalDamage(session, enemy, basicRaw, dodgedByBasic: true);
        double qExpected = ExpectedPhysicalDamage(session, enemy, basicRaw + Math.Round(basicRaw * 0.5), dodgedByBasic: true);

        // 月光剑原始公式：45% 最大生命 - (1-物穿)*护甲
        double wRaw = Math.Max(0, Math.Round(enemy.Stats.MaxHp * 0.45 - def));
        double wExpected = ExpectedPhysicalDamage(session, enemy, wRaw, dodgedByBasic: false);

        if (enemy.Stats.Hp <= basicExpected && me.Status.CanBasicAttack())
            return;

        bool highHp = enemy.Stats.Hp > enemy.Stats.MaxHp * 0.55;
        bool lowArmorHighAtk = def <= 2 && atk >= 10;
        bool qPreferred = !highHp || lowArmorHighAtk || enemy.Stats.Hp <= qExpected;

        if (mp >= wCost && !qPreferred && TryAddSkill(list, session, me, SkillSlot.W))
            return;
        if (mp >= qCost && qPreferred && qExpected >= wExpected && TryAddSkill(list, session, me, SkillSlot.Q))
            return;
        if (mp >= wCost && TryAddSkill(list, session, me, SkillSlot.W))
            return;
        if (mp >= qCost && TryAddSkill(list, session, me, SkillSlot.Q))
            return;
    }

    /// <summary>苏璟静：R 公主号令开局；E 光炽剑 → W 裂缝 → 下回合普攻（+3 攻并触发光炽剑）；Q 闪现+ 防物理普攻。</summary>
    private static void PlanSuJingJing(BattleSession session, BattleSide side, Combatant me, Combatant enemy, List<PlayerAction> list)
    {
        int mp = me.Stats.Mp;
        int qCost = me.GetSkill(SkillSlot.Q)?.Definition.Mp ?? 8;
        int wCost = me.GetSkill(SkillSlot.W)?.Definition.Mp ?? 8;
        int eCost = me.GetSkill(SkillSlot.E)?.Definition.Mp ?? 8;
        int rCost = me.GetSkill(SkillSlot.R)?.Definition.Mp ?? 10;

        bool lightSword = me.Buffs.Has("light_sword");
        bool riftAtk = me.Buffs.Has("rift_atk");
        int guards = (int)(me.GetSkill(SkillSlot.R)?.GetState("guards") ?? 0);
        var threat = AiLethality.Assess(session, side);

        // 连招完成：光炽剑+裂缝增攻同时就绪 → 立刻普攻打出最高收益
        if (lightSword && riftAtk && me.Status.CanBasicAttack() && !enemy.Buffs.Has("hourglass"))
            return;

        // 公主号令：最好一开始就释放，禁卫军耗尽后再补
        if (guards <= 0 && mp >= rCost && TryAddSkill(list, session, me, SkillSlot.R))
            return;

        // 高危/致命：先补防御（闪现+ 对物理普攻 80% 闪避；禁卫军 3 名各挡 4 点），不铺垫长连招
        if (threat.Level != LethalityLevel.Safe)
        {
            if (!me.Buffs.Has("flash_plus") && mp >= qCost && IsEnemyPhysicalBasic(session, enemy)
                && TryAddSkill(list, session, me, SkillSlot.Q))
                return;
            if (threat.Level == LethalityLevel.Lethal)
                return; // 留给普攻兜底，不开光炽剑/裂缝空过本回合
        }

        // 闪现+：对物理/普攻系防御（80% 闪避普攻 + 2 魔抗）；血量吃紧时优先于后续连招
        if (!me.Buffs.Has("flash_plus") && mp >= qCost && IsEnemyPhysicalBasic(session, enemy)
            && me.Stats.Hp <= me.Stats.MaxHp * 0.6
            && TryAddSkill(list, session, me, SkillSlot.Q))
            return;

        // 光炽剑：下一次普攻附带 5 回血 + 9 魔伤（结晶1），未挂标记先挂
        if (!lightSword && mp >= eCost && TryAddSkill(list, session, me, SkillSlot.E))
            return;

        // 裂缝：下回合攻 +3 并使敌方战斗不能，接在光炽剑之后
        if (lightSword && !riftAtk && mp >= wCost && !enemy.Buffs.Has("hourglass")
            && TryAddSkill(list, session, me, SkillSlot.W))
            return;

        // 闪现+：非紧急时作为连招后的防御补充
        if (!me.Buffs.Has("flash_plus") && mp >= qCost && IsEnemyPhysicalBasic(session, enemy)
            && TryAddSkill(list, session, me, SkillSlot.Q))
            return;
    }

    /// <summary>
    /// 维多利娜：纯普攻英雄。安全时圣歌→普攻→普攻（圣歌持续 3 回合，可覆盖 2 次普攻，掉了再补）；
    /// 斩杀线高危/致命或圣歌空窗期能直接普攻收掉对方时，不硬放圣歌空过，改为普攻/回复苟住。
    /// </summary>
    private static void PlanWeiDuoLiNa(BattleSession session, BattleSide side, Combatant me, Combatant enemy, List<PlayerAction> list)
    {
        int mp = me.Stats.Mp;
        int wCost = me.GetSkill(SkillSlot.W)?.Definition.Mp ?? 8;
        bool hasAnthem = me.Buffs.Has("anthem_atk") || me.Buffs.Has("anthem_def");
        if (hasAnthem)
            return; // 圣歌生效中（覆盖 2 次普攻）→ 一直普攻

        if (!me.Status.CanCast() || mp < wCost)
            return;

        // 敌方有时光沙漏（普攻被吸收）时，圣歌是唯一有价值的动作
        if (enemy.Buffs.Has("hourglass"))
        {
            TryAddSkill(list, session, me, SkillSlot.W);
            return;
        }

        var threat = AiLethality.Assess(session, side);
        if (threat.Level != LethalityLevel.Safe)
            return; // 预计被斩杀/高危：普攻苟住（或先用回复药），别硬放圣歌空过

        // 能一发普攻收掉对方就不必起圣歌
        double basicRaw = BasicAttackRawDamage(session, me, enemy);
        double basicExpected = ExpectedPhysicalDamage(session, enemy, basicRaw, dodgedByBasic: true);
        if (me.Status.CanBasicAttack() && enemy.Stats.Hp <= basicExpected)
            return;

        TryAddSkill(list, session, me, SkillSlot.W);
    }

    // ==================== 公共工具 ====================

    private static void AddEmergencyHeal(BattlePlayer player, Combatant me, List<PlayerAction> list)
    {
        if (me.Stats.Hp > me.Stats.MaxHp * 0.55) return;
        if (player.Box.Contains(4)) list.Add(new UseItemAction(4));
        else if (player.Box.Contains(3)) list.Add(new UseItemAction(3));
    }

    /// <summary>蓝量见底且存在放不出的技能时，用道具盒里的魔力填充剂补蓝（II 回满 &gt; I 回 7 点）。</summary>
    private static void AddManaFiller(BattleSession session, BattlePlayer player, Combatant me, List<PlayerAction> list)
    {
        if (me.Stats.MaxMp <= 0) return;
        if (AiDraftStrategy.Profile(session.Catalog, me.Hero.Id).Magical < 0.5) return;
        if (me.Stats.Mp > Math.Max(2, me.Stats.MaxMp * 0.25)) return;

        bool blocked = false;
        foreach (var slot in new[] { SkillSlot.Q, SkillSlot.W, SkillSlot.E, SkillSlot.R })
        {
            var skill = me.GetSkill(slot);
            if (skill is not null && skill.Definition.Mp > me.Stats.Mp)
            {
                blocked = true;
                break;
            }
        }
        if (!blocked) return;

        if (player.Box.Contains(8)) list.Add(new UseItemAction(8));
        else if (player.Box.Contains(7)) list.Add(new UseItemAction(7));
    }

    private static bool TryAddSkill(List<PlayerAction> list, BattleSession session, Combatant me, SkillSlot slot, bool chainQ = false)
    {
        _ = session;
        if (!me.Status.CanCast()) return false;
        var skill = me.GetSkill(slot);
        if (skill is null) return false;
        int cost = skill.Definition.Mp;
        if (chainQ)
        {
            var q = me.GetSkill(SkillSlot.Q);
            if (q is null) return false;
            cost += q.Definition.Mp;
        }
        if (me.Stats.Mp < cost) return false;
        list.Add(new CastSkillAction(slot, chainQ));
        return true;
    }

    private static int Digit(int value) => Math.Abs(value) % 10;

    public static bool IsEnemyHardThreat(BattleSession session, Combatant enemy)
    {
        // 按英雄基础输出定位判断“软/硬输出”：软输出法师（张可汐/郑心予等）即使买了红月神杖也不算强硬输出
        _ = session;
        return enemy.Hero.Atk >= 6 || enemy.Hero.Id == 4;
    }

    public static bool IsEnemyPhysicalBasic(BattleSession session, Combatant enemy)
    {
        var profile = AiDraftStrategy.Profile(session.Catalog, enemy.Hero.Id);
        return profile.Basic >= 0.55 || (profile.Physical >= 0.55 && enemy.Hero.Atk >= 5);
    }

    private static bool HasPhysicalAttackGear(BattleSession session, BattleSide side, Combatant me)
    {
        var ids = me.Equipment.WornIds.Concat(session.Player(side).Box.Items).Distinct();
        foreach (int itemId in ids)
        {
            if (itemId == StudentBadgeId) continue; // 行动力装不是物理输出装
            var item = session.Catalog.GetItem(itemId);
            if (item.Kind != ItemKind.Equipment) continue;
            if (item.Stats.Atk > 0 || item.Effect is "eagle_bow" or "hunter_dagger" or "longsword")
                return true;
        }
        return false;
    }

    /// <summary>普攻原始伤害（攻击力 − 折后护甲；未计闪避/减伤；可附临时攻击加成或鹰角弓）。</summary>
    private static double BasicAttackRawDamage(BattleSession session, Combatant attacker, Combatant defender, int attackBonus = 0)
    {
        double atk = StatsResolver.Attack(session, attacker) + attackBonus;
        double def = Math.Round(StatsResolver.Defense(session, defender) * (1 - StatsResolver.ArmorPenetration(session, attacker)));
        double d = Math.Max(0, Math.Round(atk - def));
        if (attacker.Equipment.IsWorn(16)) d = Math.Round(d * 1.42);
        return d;
    }

    /// <summary>物理伤害估算：可选计入普攻闪避；再套坚韧之盾与物理减伤。</summary>
    private static double ExpectedPhysicalDamage(BattleSession session, Combatant defender, double raw, bool dodgedByBasic)
    {
        double d = raw;
        if (defender.Equipment.IsWorn(22)) d = Math.Round(d * 0.75);
        d = Math.Round(d * (1 - StatsResolver.PhysicalDamageReduction(session, defender)));
        if (dodgedByBasic)
        {
            double dodgeChance = defender.Buffs.Has("flash_plus") ? 0.8 : defender.Buffs.Has("flash") ? 0.6 : 0.0;
            d *= (1 - dodgeChance);
        }
        return d;
    }
}
