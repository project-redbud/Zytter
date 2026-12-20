using Zytter.Core.Battle;
using Zytter.Core.Data;
using Zytter.Core.Heroes;

namespace Zytter.Core.Ai;

/// <summary>
/// 单人练习模式的服务器侧 AI 对局内决策（战斗行动/商店/装备/复苏）。
/// 禁选（B/P）体系策略见 <see cref="AiDraftStrategy"/>。纯函数式启发策略，无状态；
/// 决策只读会话并返回「意图」，实际执行由 AiDriver 提交为权威命令，
/// 引擎校验失败时按候选优先级回退（保证永不因非法操作卡死）。
/// </summary>
public static class AiBrain
{
    // 禁选（B/P）策略已迁移到 AiDraftStrategy（主普攻/主技能 × 主物理/主魔法 + 动态 BP）。

    // ==================== 战斗行动 ====================

    /// <summary>
    /// 构建行动候选（按优先级从高到低）：低血喝药 → 逐英雄攻略决策表（<see cref="AiHeroPolicy"/>）
    /// → 普攻 → 放弃。由 AiDriver 依次尝试，规则校验失败自动回退。
    /// </summary>
    public static IReadOnlyList<PlayerAction> BuildActionCandidates(BattleSession session, BattleSide side) =>
        AiHeroPolicy.BuildActionCandidates(session, side);

    // ==================== 商店 ====================

    // ---- 物品 ID（与 Data/items.json 对应） ----
    public const int RoundExtendId = 1;
    public const int SmallPotionId = 2;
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

    /// <summary>
    /// 当前阵容下 AI 期望购买的装备优先级（按顺序取前两件填满 Z/X 槽）：
    /// 红月神杖（通用）→ 针对阵容的夜宴之声(敌方有张可汐)/破军之矛(敌方有郑心予)
    /// → 流派装：法师/魔法(紫月神杖或新叶手札)、普攻(青烟/猎杀者/鹰角弓) → 其余装备按性价比补位。
    /// </summary>
    public static IReadOnlyList<int> DesiredEquipmentOrder(BattleSession session, BattleSide side)
    {
        var player = session.Player(side);
        var hero = player.Current?.Hero;
        var enemyRoster = session.Player(side.Opponent()).Roster;
        var list = new List<int>();

        // 0. 刘晓释·秒杀路线（对方为软输出）：按攻略穿防御装备提高生存，靠 Q/E 磨出秒杀
        var enemyCurrent = session.Opponent(side).Current;
        if (hero is { Id: 2 } && enemyCurrent is not null && !AiHeroPolicy.IsEnemyHardThreat(session, enemyCurrent))
        {
            bool physical = AiHeroPolicy.IsEnemyPhysicalBasic(session, enemyCurrent);
            list.Add(physical ? ToughShieldId : MoonCloakId);
            list.Add(GuardRingId);
            list.Add(physical ? MoonCloakId : ToughShieldId);
            list.Add(VickyRobeId);
            return list;
        }

        // 1. 红月神杖（通用，所有英雄优先；第二次购买升级为二阶）
        if (!OwnsEquipment(player, RedMoonStaffTier2Id))
            list.Add(RedMoonStaffId);

        // 1.5 奕阳（概率论）：攻略首推学生会的会徽 +3 行动力（基础 4 + 3 + 屠杀之风 2 = 9 → 暗影之刺必中），
        //     优先级高于功能针对装；两件套 红月 + 会徽 即可成形
        if (hero is { Id: 1 })
            list.Add(StudentBadgeId);

        // 2. 根据敌方阵容选择功能装
        if (enemyRoster.Any(h => h.Id == 8)) // 张可汐：冰雪十字/汐之抉择强控 → 夜宴之声抵挡控制
            list.Add(NightBanquetId);
        if (enemyRoster.Any(h => h.Id == 9)) // 郑心予：依赖魔法值/回蓝 → 破军之矛封锁魔回
            list.Add(PojunSpearId);

        // 3. 按英雄流派选择
        if (hero is not null)
        {
            if (IsMage(hero))
            {
                // 法师/魔法：回蓝稳定(>=3)优先紫月神杖（技能持续输出）；其余偏爆发魔法优先新叶手札（魔穿）
                if (hero.Remp >= 3)
                {
                    list.Add(PurpleMoonStaffId);
                    list.Add(NewLeafNotesId);
                }
                else
                {
                    list.Add(NewLeafNotesId);
                    list.Add(PurpleMoonStaffId);
                }
            }
            else
            {
                // 普攻系：鹰角弓 → 猎杀者 → 青烟 强度递增，统一按「青烟 > 猎杀者 > 鹰角弓」排序，
                // 不按英雄/阵容区分；有钱就买更好的，钱不够则买得起的下一档（见 ChooseShopPurchase）
                list.Add(QingyanSwordId);
                list.Add(HunterDaggerId);
                list.Add(EagleBowId);
            }
        }

        // 4. “等”：其余装备按性价比补位（二阶红月只能通过升级获得，不直接购买）
        foreach (var item in session.Catalog.Items.Values
                     .Where(i => i.Kind == ItemKind.Equipment && i.Id != RedMoonStaffTier2Id)
                     .OrderByDescending(EquipmentScore))
        {
            if (!list.Contains(item.Id))
                list.Add(item.Id);
        }
        return list;
    }

    /// <summary>英雄流派判定：魔法值上限 >= 12 视为法师/魔法型，其余为普攻物理型。</summary>
    private static bool IsMage(HeroDefinition hero) => hero.Mp >= 12;

    private static bool OwnsEquipment(BattlePlayer player, int itemId)
    {
        if (player.Box.Contains(itemId)) return true;
        var equipment = player.Current?.Equipment;
        return equipment is not null && (equipment.IsWorn(itemId) || equipment.Consumed.Contains(itemId));
    }

    private static int OwnedEquipmentCount(BattlePlayer player, GameDataCatalog catalog)
    {
        int boxed = player.Box.Items.Count(id => catalog.GetItem(id).Kind == ItemKind.Equipment);
        var equipment = player.Current?.Equipment;
        int worn = equipment is null ? 0
            : (equipment.GetWorn(EquipmentSlot.Z) is null ? 0 : 1)
            + (equipment.GetWorn(EquipmentSlot.X) is null ? 0 : 1);
        return boxed + worn;
    }

    /// <summary>挑选本回合要购买的物品（null 表示暂不买/攒钱）。每个商店回合由 AiDriver 循环调用直到返回 null。</summary>
    public static int? ChooseShopPurchase(BattleSession session, BattleSide side)
    {
        var player = session.Player(side);
        var me = player.Current;
        var catalog = session.Catalog;
        int gold = player.Wallet.Gold;

        // 0. 回合延时道具：最后一个商店回合（如 32 / 37 回合，之后已无商店）且己方劣势时购买 1 次，
        //    争取 +5 回合翻盘；优势方不浪费金币，每局每玩家限购 1 次
        if (!player.RoundExtendPurchased && IsLastShopChance(session) && gold >= catalog.GetItem(RoundExtendId).Gold
            && IsBehind(session, side))
        {
            return RoundExtendId;
        }

        // 1. 回血：只买商店即时回复的「回复药」（id 2）；累计买满 3 次后不再买回血
        if (player.SmallPotionPurchased < 3 && me is not null && !me.IsDead
            && me.Stats.Hp < me.Stats.MaxHp * 0.6)
        {
            if (gold >= catalog.GetItem(SmallPotionId).Gold)
                return SmallPotionId;
        }

        // 1.5 刘晓释·秒杀路线（敌方软输出）：只买防御装，买不起就攒钱；不拿攻击装/补位装占装备槽
        var heroDef = me?.Hero;
        var enemyCur = session.Opponent(side).Current;
        if (heroDef is { Id: 2 } && enemyCur is not null && !AiHeroPolicy.IsEnemyHardThreat(session, enemyCur))
        {
            if (OwnedEquipmentCount(player, catalog) >= 2)
                return null;
            foreach (int candidate in DesiredEquipmentOrder(session, side))
            {
                if (OwnsEquipment(player, candidate)) continue;
                if (gold >= catalog.GetItem(candidate).Gold) return candidate;
            }
            return null;
        }

        // 2. 红月神杖（通用）优先：已有一阶但未升二阶时先攒钱/购买第二次完成升级
        bool ownsRed = OwnsEquipment(player, RedMoonStaffId);
        bool ownsRed2 = OwnsEquipment(player, RedMoonStaffTier2Id);
        if (ownsRed && !ownsRed2)
        {
            int upgradeCost = catalog.GetItem(RedMoonStaffId).Gold;
            if (gold >= upgradeCost)
                return RedMoonStaffId;
            // 买不起升级时继续往下看是否有买得起的其他装备
        }

        // 装备槽最多两件（盒中待穿 + 已穿戴）；满两件不再买新装备
        if (OwnedEquipmentCount(player, catalog) >= 2)
            return null;

        // 3. 按优先级购买尚未拥有且买得起的装备：有钱就买好的（列表靠前=更强），
        //    当前最优买不起时继续找下一档买得起的，不空攒；全部买不起/已拥有则返回 null
        foreach (int candidate in DesiredEquipmentOrder(session, side))
        {
            if (candidate == RedMoonStaffTier2Id) continue;
            if (candidate == RedMoonStaffId)
            {
                if (ownsRed2) continue; // 已升二阶不再重复购买；已有一阶时允许购买第二次用于升级
            }
            else if (OwnsEquipment(player, candidate))
            {
                continue;
            }
            int cost = catalog.GetItem(candidate).Gold;
            if (gold < cost)
                continue; // 买不起更强的这一档 → 看下一档
            return candidate;
        }
        return null;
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

    /// <summary>装备性价比打分（无属性被动给固定分，用于“等”补位排序）。</summary>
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

    /// <summary>挑选要穿戴的装备（盒中第一件尚未穿戴的装备，null 表示无）。</summary>
    public static int? ChooseEquip(BattleSession session, BattleSide side)
    {
        var player = session.Player(side);
        var me = player.Current;
        if (me is null) return null;

        bool hasFreeSlot = me.Equipment.GetWorn(EquipmentSlot.Z) is null
                        || me.Equipment.GetWorn(EquipmentSlot.X) is null;
        if (!hasFreeSlot) return null;

        foreach (var itemId in player.Box.Items)
        {
            if (session.Catalog.GetItem(itemId).Kind == ItemKind.Equipment)
                return itemId;
        }
        return null;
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
