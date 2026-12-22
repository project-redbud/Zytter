using Zytter.Core.Battle;
using Zytter.Core.Data;
using Zytter.Core.Heroes;

namespace Zytter.Core.Ai;

/// <summary>
/// 单人练习模式 / 托管的服务器侧 AI 对局内决策（战斗行动/商店/装备/复苏）。
/// 禁选（B/P）体系策略见 <see cref="AiDraftStrategy"/>。纯函数式启发策略，无状态；
/// 决策只读会话并返回「意图」，实际执行由 AiDriver 提交为权威命令，
/// 引擎校验失败时按候选优先级回退（保证永不因非法操作卡死）。
/// </summary>
public static class AiBrain
{
    // 禁选（B/P）策略已迁移到 AiDraftStrategy（主普攻/主技能 × 主物理/主魔法 + 动态 BP）。

    // ==================== 战斗行动 ====================

    /// <summary>
    /// 构建行动候选（按优先级从高到低）：低血喝药/补蓝 → 逐英雄攻略决策表（<see cref="AiHeroPolicy"/>）
    /// → 普攻 → 放弃。由 AiDriver 依次尝试，规则校验失败自动回退。
    /// </summary>
    public static IReadOnlyList<PlayerAction> BuildActionCandidates(BattleSession session, BattleSide side) =>
        AiHeroPolicy.BuildActionCandidates(session, side);

    // ==================== 商店 ====================

    // ---- 物品 ID（与 Data/items.json 对应） ----
    public const int RoundExtendId = 1;
    public const int SmallPotionId = 2;
    private const int MidPotionId = 3;
    private const int LargePotionId = 4;
    private const int MpFiller1Id = 7;
    private const int MpFiller2Id = 8;
    private const int RedMoonStaffId = 14;
    private const int RedMoonStaffTier2Id = 27;
    private const int PurpleMoonStaffId = 13;
    private const int QingyanSwordId = 15;
    private const int EagleBowId = 16;
    private const int HunterDaggerId = 17;
    private const int NewLeafNotesId = 18;
    private const int PojunSpearId = 19;
    private const int NightBanquetId = 26;
    private const int StudentBadgeId = 25;
    private const int VickyRobeId = 20;
    private const int MoonCloakId = 21;
    private const int ToughShieldId = 22;
    private const int GuardRingId = 23;
    private const int EnduranceAuraId = 24;

    /// <summary>拥有的装备总数上限（2 件穿戴 + 最多 2 件替换备选，避免无意义囤积）。</summary>
    private const int MaxOwnedEquipment = 4;

    /// <summary>
    /// 当前局势下 AI 期望购买/保留的装备优先级（从高到低）。
    /// 设计原则（按装备性价比与斩杀线模型）：
    /// - 红月→二阶红月为通用 T0（除刘晓释纯防御秒杀路线外都先做）；
    /// - 被斩杀/高危时对应抗性装（对法核圣月斗篷、对物核长袍/坚韧盾）优先；强控威胁优先夜宴之声；
    /// - 奕阳优先学生会的会徽凑行动力 9；
    /// - 物理系 长剑(朝醉青烟) &gt; 狩猎者匕首 &gt; 鹰角弓；法师敌魔抗高先手札、否则紫月/耐久光环；
    /// - 其余按局势兜底防御装（后期物理可换坚韧者之盾，法术爆发换圣月斗篷）。
    /// </summary>
    public static IReadOnlyList<int> DesiredEquipmentOrder(BattleSession session, BattleSide side)
    {
        var player = session.Player(side);
        var hero = player.Current?.Hero;
        if (hero is null) return Array.Empty<int>();
        var plan = new List<int>();
        void AddOnce(int id)
        {
            if (!plan.Contains(id)) plan.Add(id);
        }

        var enemyPlayer = session.Opponent(side);
        var enemyCurrent = enemyPlayer.Current;

        // 0. 刘晓释·秒杀路线（对方为软输出）：按攻略穿防御装备提高生存，靠 Q/E 磨出秒杀
        if (hero.Id == 2 && enemyCurrent is not null && !AiHeroPolicy.IsEnemyHardThreat(session, enemyCurrent))
        {
            bool physical = AiHeroPolicy.IsEnemyPhysicalBasic(session, enemyCurrent);
            AddOnce(physical ? ToughShieldId : MoonCloakId);
            AddOnce(GuardRingId);
            AddOnce(physical ? MoonCloakId : ToughShieldId);
            AddOnce(VickyRobeId);
            return plan;
        }

        // 装备排序使用「忽略我方已穿防御装」的威胁评估：否则穿上斗篷/坚韧盾→威胁降级→排序变化想换下→威胁恢复升级，
        // 会与 ChooseEquip 形成每 tick 反复替换的自反馈死循环（实机日志曾出现 鹰角弓↔圣月斗篷 无限互穿）。
        var threat = AiLethality.Assess(session, side, forShop: session.Phase == BattlePhase.Shop, ignoreDefenderEquipment: true);
        bool urgentDefense = threat.Level != LethalityLevel.Safe;
        int effectiveRound = session.Phase == BattlePhase.Shop ? Math.Max(1, session.NextRound) : Math.Max(1, session.Round);

        // 1. 红月神杖（通用 T0；第二次购买自动升级为二阶红月）
        AddOnce(RedMoonStaffId);

        // 2. 被斩杀 / 高危：先补对应抗性（法系爆发→圣月斗篷；物理爆发→高单次伤害用坚韧盾，否则先长袍）
        if (urgentDefense)
        {
            if (threat.MagicDominant)
            {
                AddOnce(MoonCloakId);
            }
            else
            {
                if (threat.PhysicalThreat >= 12 || effectiveRound >= 13)
                    AddOnce(ToughShieldId);
                AddOnce(VickyRobeId);
                AddOnce(ToughShieldId);
            }
        }

        // 3. 奕阳（概率论）：学生会的会徽 +3 行动力（基础 4 + 3 + 屠杀之风 2 = 9 → 暗影之刺必中）
        if (hero.Id == 1)
            AddOnce(StudentBadgeId);

        // 4. 强控针对：夜宴之声（张可汐/张枫/谢悠涵）
        if (threat.ControlThreat && player.NightBanquetUses < 3)
            AddOnce(NightBanquetId);

        // 5. 按英雄流派选择核心输出
        bool highMr = threat.HighMagicResistance;
        if (IsPhysicalHero(session.Catalog, hero))
        {
            // 物理：长剑 > 猎杀者 > 鹰角弓（买得起就买更好的；买不起先用平价过渡，之后自动升级替换）
            AddOnce(QingyanSwordId);
            AddOnce(HunterDaggerId);
            AddOnce(EagleBowId);
        }
        else if (hero.Id != 1) // 奕阳已有会徽作为第二槽；其余法师/技能型
        {
            if (highMr)
            {
                // 对手魔抗高（含圣月斗篷/基础魔抗 ≥3）：40% 魔穿的手札优先
                AddOnce(NewLeafNotesId);
                AddOnce(PurpleMoonStaffId);
                AddOnce(EnduranceAuraId);
            }
            else
            {
                // 对手魔抗低：紫月神杖（+2 行动 +2 回蓝 + 技能 4+4）或只缺蓝时耐久光环
                AddOnce(PurpleMoonStaffId);
                AddOnce(EnduranceAuraId);
                AddOnce(NewLeafNotesId);
            }
        }

        // 6. 兜底防御（局势变化时替换：后期长袍换斗篷 / 物理爆发换坚韧盾）
        if (threat.MagicDominant)
        {
            AddOnce(MoonCloakId);
        }
        else
        {
            if (effectiveRound >= 13 || threat.PhysicalThreat >= 12)
                AddOnce(ToughShieldId);
            AddOnce(VickyRobeId);
        }

        // 7. 其余高性价比装备补位（仅当前面都没有可买时兜底；破军之矛性价比低不主动购买；
        //    面对法核不买无针对的维多利娜长袍、面对纯物理不买圣月斗篷）
        foreach (var item in session.Catalog.Items.Values
                     .Where(i => i.Kind == ItemKind.Equipment && i.Id != RedMoonStaffTier2Id && i.Id != PojunSpearId)
                     .OrderByDescending(EquipmentScore))
        {
            if (threat.MagicDominant && item.Id == VickyRobeId) continue;
            if (!threat.MagicDominant && threat.PhysicalThreat >= threat.MagicThreat && item.Id == MoonCloakId) continue;
            AddOnce(item.Id);
        }
        return plan;
    }

    /// <summary>英雄流派判定：以物理伤害为主的物理系（刘晓释/杨圣诺/罗天杰/刘珂明/维多利娜）。</summary>
    private static bool IsPhysicalHero(GameDataCatalog catalog, HeroDefinition hero) =>
        AiDraftStrategy.Profile(catalog, hero.Id).Physical >= 0.55;

    private static bool OwnsEquipment(BattlePlayer player, int itemId)
    {
        if (player.Box.Contains(itemId)) return true;
        var equipment = player.Current?.Equipment;
        return equipment is not null && (equipment.IsWorn(itemId) || equipment.Consumed.Contains(itemId));
    }

    /// <summary>已拥有（穿戴中 + 道具盒 + 已吃）的装备件数（用于控制囤积上限）。</summary>
    private static int OwnedEquipmentCount(BattlePlayer player, GameDataCatalog catalog)
    {
        var ids = new HashSet<int>();
        foreach (int id in player.Box.Items)
            if (catalog.GetItem(id).Kind == ItemKind.Equipment) ids.Add(id);
        var equipment = player.Current?.Equipment;
        if (equipment is not null)
        {
            foreach (var slot in new[] { EquipmentSlot.Z, EquipmentSlot.X })
                if (equipment.GetWorn(slot) is int id) ids.Add(id);
            foreach (int id in equipment.Consumed) ids.Add(id);
        }
        return ids.Count;
    }

    /// <summary>挑选本回合要购买的物品（null 表示暂不买/攒钱）。每个商店回合由 AiDriver 循环调用直到返回 null。</summary>
    public static int? ChooseShopPurchase(BattleSession session, BattleSide side)
    {
        var player = session.Player(side);
        var me = player.Current;
        var catalog = session.Catalog;
        int gold = player.Wallet.Gold;
        if (me is null || me.IsDead) return null;

        // 0. 回合延时道具：最后一个商店回合（如 32 / 37 回合，之后已无商店）且己方劣势时购买 1 次，
        //    争取 +5 回合翻盘；优势方不浪费金币，每局每玩家限购 1 次
        if (!player.RoundExtendPurchased && IsLastShopChance(session) && gold >= catalog.GetItem(RoundExtendId).Gold
            && IsBehind(session, side))
        {
            return RoundExtendId;
        }

        bool overtime = session.NextRound >= session.Config.InitialRoundLimit;
        var threat = AiLethality.Assess(session, side, forShop: true);
        bool defenseRoute = me.Hero.Id == 2 && session.Opponent(side).Current is { } softEnemy
                            && !AiHeroPolicy.IsEnemyHardThreat(session, softEnemy);

        int ownedTotal = OwnedEquipmentCount(player, catalog);

        // 1. 致命威胁下优先买针对性保命装（抗性/夜宴），避免把钱花在三瓶小回复药 + 无针对防具上
        if (!defenseRoute && threat.Level == LethalityLevel.Lethal && ownedTotal < MaxOwnedEquipment)
        {
            int? emergency = ChooseDefensiveEmergency(session, side, threat, gold, catalog);
            if (emergency is int eid) return eid;
        }

        // 2. 红月神杖 / 升级二阶红月（通用 T0；除刘晓释纯防御路线）
        if (!defenseRoute && ownedTotal < MaxOwnedEquipment)
        {
            bool ownsRed2 = OwnsEquipment(player, RedMoonStaffTier2Id);
            int redCost = catalog.GetItem(RedMoonStaffId).Gold;
            if (!ownsRed2 && gold >= redCost)
                return RedMoonStaffId; // 未拥有→购买；已有一阶→再买一次自动升级为二阶
        }

        // 3. 当前局势下的第二槽装备：按优先级选「可负担且能进入最佳两件套」的候选
        if (ownedTotal < MaxOwnedEquipment)
        {
            var plan = DesiredEquipmentOrder(session, side).ToList();
            bool redPlanned = plan.Contains(RedMoonStaffId) && !OwnsEquipment(player, RedMoonStaffTier2Id);
            bool redOwned = OwnsEquipment(player, RedMoonStaffTier2Id) || OwnsEquipment(player, RedMoonStaffId);
            bool reserveRedSlot = !defenseRoute && (redPlanned || redOwned);
            int maxNonRed = reserveRedSlot ? 1 : 2;

            var ownedNonRed = CollectOwnedNonRed(player, catalog);
            var ownedRanks = ownedNonRed.Select(id => RankInPlan(plan, id)).OrderBy(r => r).ToList();

            foreach (int candidate in plan)
            {
                if (candidate == RedMoonStaffId || candidate == RedMoonStaffTier2Id) continue;
                if (OwnsEquipment(player, candidate)) continue;
                int cost = catalog.GetItem(candidate).Gold;
                if (gold < cost) continue;

                int candRank = RankInPlan(plan, candidate);
                if (ownedRanks.Count < maxNonRed)
                    return candidate;
                int worstTopRank = ownedRanks[maxNonRed - 1];
                if (candRank < worstTopRank)
                    return candidate; // 可替换当前较弱的装备（鹰角弓/猎杀者 → 长剑、长袍 → 圣月斗篷）
            }
        }

        // 4. 消耗品（装备优先；只有剩余金币且确实需要才买；小回复药前期最多 1~2 个，血量健康/后期不买）
        int hp = me.Stats.Hp;
        double hpPct = me.Stats.MaxHp > 0 ? (double)hp / me.Stats.MaxHp : 0;
        bool needHeal = hpPct <= 0.55
                        || (threat.Level == LethalityLevel.Lethal && hp < me.Stats.MaxHp);

        if (needHeal && !overtime)
        {
            bool healInBox = player.Box.Contains(LargePotionId) || player.Box.Contains(MidPotionId);
            if (!healInBox)
            {
                int largeCost = catalog.GetItem(LargePotionId).Gold;
                int midCost = catalog.GetItem(MidPotionId).Gold;
                // 大回复药（3 金：11 生命 + 60% 魔法）综合性价比最高；其次中回复药（2 金）
                if (gold >= largeCost)
                    return LargePotionId;
                if (gold >= midCost)
                    return MidPotionId;
            }
        }

        // 魔力填充剂：蓝量见底且关键技能放不出时补蓝（II 回满 2 金 > I 回 7 点 1 金）
        if (!overtime && IsSpellcaster(catalog, me.Hero)
            && me.Stats.Mp <= Math.Max(2, me.Stats.MaxMp * 0.25)
            && me.Stats.Mp < MaxSkillCost(me))
        {
            if (!player.Box.Contains(MpFiller2Id) && gold >= catalog.GetItem(MpFiller2Id).Gold)
                return MpFiller2Id;
            if (!player.Box.Contains(MpFiller1Id) && gold >= catalog.GetItem(MpFiller1Id).Gold)
                return MpFiller1Id;
        }

        // 小回复药：即买即回 2 血；前期最多 2 次、血量健康不买、后期不买，且只有买完装备/别的都买不起时才考虑
        if (!overtime && session.NextRound <= 20 && player.SmallPotionPurchased < 2
            && hpPct <= 0.6 && gold >= catalog.GetItem(SmallPotionId).Gold)
        {
            return SmallPotionId;
        }

        return null;
    }

    /// <summary>致命威胁下的保命装选择：优先对应抗性装，其次夜宴之声（若敌方强控）。</summary>
    private static int? ChooseDefensiveEmergency(
        BattleSession session, BattleSide side, LethalityAssessment threat, int gold, GameDataCatalog catalog)
    {
        var player = session.Player(side);
        int round = session.Phase == BattlePhase.Shop ? Math.Max(1, session.NextRound) : Math.Max(1, session.Round);
        var candidates = new List<int>();

        if (threat.MagicDominant)
        {
            candidates.Add(MoonCloakId);
            if (threat.PhysicalThreat >= 8) candidates.Add(VickyRobeId);
            candidates.Add(ToughShieldId);
        }
        else
        {
            if (threat.PhysicalThreat >= 12 || round >= 13)
                candidates.Add(ToughShieldId);
            candidates.Add(VickyRobeId);
            candidates.Add(ToughShieldId);
            candidates.Add(MoonCloakId);
        }

        if (threat.ControlThreat && player.NightBanquetUses < 3)
            candidates.Add(NightBanquetId);

        foreach (int id in candidates)
        {
            if (OwnsEquipment(player, id)) continue;
            if (gold >= catalog.GetItem(id).Gold)
                return id;
        }
        return null;
    }

    private static List<int> CollectOwnedNonRed(BattlePlayer player, GameDataCatalog catalog)
    {
        var ids = new HashSet<int>();
        foreach (int id in player.Box.Items)
        {
            if (id == RedMoonStaffId || id == RedMoonStaffTier2Id) continue;
            if (catalog.GetItem(id).Kind == ItemKind.Equipment) ids.Add(id);
        }
        var equipment = player.Current?.Equipment;
        if (equipment is not null)
        {
            foreach (var slot in new[] { EquipmentSlot.Z, EquipmentSlot.X })
            {
                if (equipment.GetWorn(slot) is int id && id != RedMoonStaffId && id != RedMoonStaffTier2Id)
                    ids.Add(id);
            }
            foreach (int id in equipment.Consumed)
                if (id != RedMoonStaffId && id != RedMoonStaffTier2Id) ids.Add(id);
        }
        return ids.ToList();
    }

    private static int RankInPlan(List<int> plan, int itemId)
    {
        int idx = plan.IndexOf(itemId);
        return idx >= 0 ? idx : plan.Count + 100;
    }

    private static bool IsSpellcaster(GameDataCatalog catalog, HeroDefinition hero) =>
        !IsPhysicalHero(catalog, hero);

    private static int MaxSkillCost(Combatant me)
    {
        int max = 0;
        foreach (var slot in new[] { SkillSlot.Q, SkillSlot.W, SkillSlot.E, SkillSlot.R })
        {
            var skill = me.GetSkill(slot);
            if (skill is not null) max = Math.Max(max, skill.Definition.Mp);
        }
        return max;
    }

    /// <summary>当前商店是否为「最后商店回合」：本回合之后再无商店开放（剩余回合不足 5）。</summary>
    private static bool IsLastShopChance(BattleSession session) =>
        session.NextRound + 5 > session.RoundLimit;

    /// <summary>己方是否处于劣势（剩余英雄更少，或人数相同但当前英雄生命百分比明显落后）。</summary>
    private static bool IsBehind(BattleSession session, BattleSide side)
    {
        var me = session.Player(side);
        var enemy = session.Player(side.Opponent());
        int myRemaining = me.Roster.Count - me.RosterIndex;
        int enemyRemaining = enemy.Roster.Count - enemy.RosterIndex;
        if (myRemaining != enemyRemaining)
            return myRemaining < enemyRemaining;

        var mc = me.Current;
        var ec = enemy.Current;
        if (mc is null || ec is null) return mc is null && ec is not null;
        if (mc.IsDead != ec.IsDead) return mc.IsDead;

        double myPct = mc.Stats.MaxHp > 0 ? (double)mc.Stats.Hp / mc.Stats.MaxHp : 0;
        double enemyPct = ec.Stats.MaxHp > 0 ? (double)ec.Stats.Hp / ec.Stats.MaxHp : 0;
        return myPct + 0.05 < enemyPct;
    }

    /// <summary>装备性价比打分（无属性被动给固定分，用于兜底补位排序）。</summary>
    private static double EquipmentScore(ItemDefinition item)
    {
        var s = item.Stats;
        double score = s.Atk * 3 + s.Def * 2 + s.Adf * 2 + s.Xdl * 3 + s.Mpp * 2 + s.Hpp * 2
                       + s.Adp * 12 + s.App * 12;
        score += item.Effect switch
        {
            "eagle_bow" => 5,      // 普攻伤害 +42%
            "tough_shield" => 6,   // 物理伤害减免 25%
            "night_banquet" => 3,  // 抵挡 3 次强控制
            "pojun_spear" => 4,    // 物理伤害封锁魔回
            "longsword" => 5,      // +5 攻击 30% 物穿
            "hunter_dagger" => 5,  // +4 攻击 20% 物穿
            "preacher_notes" => 5, // +40% 魔穿
            _ => 0,
        };
        return score;
    }

    /// <summary>装备穿戴决策：把当前拥有的最佳两件装备穿到 Z/X 槽（必要时替换较弱的一件）。</summary>
    public static EquipDecision? ChooseEquip(BattleSession session, BattleSide side)
    {
        var player = session.Player(side);
        var me = player.Current;
        if (me is null || me.IsDead) return null;

        var plan = DesiredEquipmentOrder(session, side).ToList();
        int Rank(int id)
        {
            if (id == RedMoonStaffId || id == RedMoonStaffTier2Id) return -1;
            int idx = plan.IndexOf(id);
            return idx >= 0 ? idx : plan.Count + 100;
        }

        var owned = new HashSet<int>();
        foreach (int id in player.Box.Items)
            if (session.Catalog.GetItem(id).Kind == ItemKind.Equipment) owned.Add(id);
        var equipment = me.Equipment;
        var wornZ = equipment.GetWorn(EquipmentSlot.Z);
        var wornX = equipment.GetWorn(EquipmentSlot.X);
        var wornSet = new HashSet<int>();
        if (wornZ is int z) { owned.Add(z); wornSet.Add(z); }
        if (wornX is int x) { owned.Add(x); wornSet.Add(x); }
        if (owned.Count == 0) return null;

        // 一阶与二阶红月同为最高优先（Rank 都是 -1），若同时存在会按 id 平局反复互穿：拥有二阶时忽略一阶。
        if (owned.Contains(RedMoonStaffTier2Id)) owned.Remove(RedMoonStaffId);

        // 取评价最高的两件（红月固定第一槽；其余按当前局势计划排序）
        var best = owned.OrderBy(Rank).ThenBy(id => id).Take(2).ToList();
        if (wornSet.SetEquals(best)) return null;

        int? toEquip = null;
        foreach (int id in best)
        {
            if (!wornSet.Contains(id)) { toEquip = id; break; }
        }
        if (toEquip is not int itemId) return null;

        EquipmentSlot slot;
        if (wornZ is null) slot = EquipmentSlot.Z;
        else if (wornX is null) slot = EquipmentSlot.X;
        else slot = Rank(wornZ.Value) >= Rank(wornX.Value) ? EquipmentSlot.Z : EquipmentSlot.X;

        return new EquipDecision(itemId, slot);
    }

    /// <summary>结晶之力分支选择：按英雄攻略/装备路线（详见 <see cref="AiHeroPolicy.ChooseCrystalBranch"/>）。</summary>
    public static int ChooseCrystalBranch(BattleSession session, BattleSide side) =>
        AiHeroPolicy.ChooseCrystalBranch(session, side);

    /// <summary>复苏选择：有高级复苏胶囊用高级，否则普通，再否则取消。</summary>
    public static ReviveChoice ChooseRevive(BattleSession session, BattleSide side)
    {
        var player = session.Player(side);
        if (player.Box.Contains(6)) return ReviveChoice.UseRevivePlus;
        if (player.Box.Contains(5)) return ReviveChoice.UseRevive;
        return ReviveChoice.Cancel;
    }
}

/// <summary>装备穿戴决策：穿哪一件、放到哪个槽（有旧装备时自动替换）。</summary>
public readonly record struct EquipDecision(int ItemId, EquipmentSlot Slot);
