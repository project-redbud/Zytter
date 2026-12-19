using Zytter.Core.Battle;
using Zytter.Core.Data;
using Zytter.Core.Heroes;

namespace Zytter.Core.Ai;

/// <summary>
/// 单人练习模式的服务器侧 AI 决策（纯函数式启发策略，无状态）。
/// 决策只读会话并返回「意图」，实际执行由 AiDriver 提交为权威命令，
/// 引擎校验失败时按候选优先级回退（保证永不因非法操作卡死）。
/// </summary>
public static class AiBrain
{
    // ==================== 禁选（B/P） ====================

    /// <summary>选择要禁用的英雄：从当前可选池中随机禁用（不再固定禁杨圣诺/维多利娜等英雄）。</summary>
    public static int ChooseBan(GameDataCatalog catalog, IReadOnlyList<int> available)
    {
        if (available.Count == 0) return 0;
        return available[System.Random.Shared.Next(available.Count)];
    }

    /// <summary>选择要选用的英雄：选取综合战力最高的候选。</summary>
    public static int ChoosePick(GameDataCatalog catalog, IReadOnlyList<int> available)
    {
        if (available.Count == 0) return 0;
        return available.OrderByDescending(id => HeroPower(catalog.GetHero(id))).First();
    }

    /// <summary>英雄综合战力打分（生命/攻击权重最高，兼顾护甲魔抗行动力回蓝）。</summary>
    private static int HeroPower(HeroDefinition h) =>
        h.Hp * 2 + h.Atk * 3 + h.Def * 2 + h.Adf * 2 + h.Move * 2 + h.Remp;

    // ==================== 战斗行动 ====================

    /// <summary>
    /// 构建行动候选（按优先级从高到低）：低血喝药 → 敌方目标技能(R→E→W→Q) → 普攻 → 放弃。
    /// AI 驱动依次尝试，引擎校验失败（如状态/魔法不足）时自动回退到下一候选。
    /// </summary>
    public static IReadOnlyList<PlayerAction> BuildActionCandidates(BattleSession session, BattleSide side)
    {
        var me = session.Player(side).Current;
        if (me is null || me.IsDead)
            return new PlayerAction[] { new SkipAction() };

        var candidates = new List<PlayerAction>();
        var player = session.Player(side);

        // 1. 低血量时喝药（大回复药优先于中回复药）
        if (me.Stats.Hp < me.Stats.MaxHp * 0.5)
        {
            if (player.Box.Contains(4)) candidates.Add(new UseItemAction(4));
            else if (player.Box.Contains(3)) candidates.Add(new UseItemAction(3));
        }

        // 2. 可施法时释放敌方目标技能（终极技优先）
        if (me.Status.CanCast())
        {
            foreach (var slot in new[] { SkillSlot.R, SkillSlot.E, SkillSlot.W, SkillSlot.Q })
            {
                var skill = me.GetSkill(slot);
                if (skill is null) continue;
                if (skill.Definition.Target != SkillTarget.Enemy) continue;
                if (me.Stats.Mp >= skill.Definition.Mp)
                    candidates.Add(new CastSkillAction(slot));
            }
        }

        // 3. 可普攻时普攻
        if (me.Status.CanBasicAttack())
            candidates.Add(new BasicAttackAction());

        // 4. 兜底：放弃
        candidates.Add(new SkipAction());
        return candidates;
    }

    // ==================== 商店 ====================

    // ---- 物品 ID（与 Data/items.json 对应） ----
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

        // 1. 红月神杖（通用，所有英雄优先；第二次购买升级为二阶）
        if (!OwnsEquipment(player, RedMoonStaffTier2Id))
            list.Add(RedMoonStaffId);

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
                // 普攻系：按英雄特性首选对应装备
                switch (hero.Id)
                {
                    case 4: // 罗天杰：暴怒/断骨剑围绕普攻 → 鹰角弓
                        list.Add(EagleBowId);
                        list.Add(QingyanSwordId);
                        list.Add(HunterDaggerId);
                        break;
                    case 10: // 刘珂明：剑舞/月光剑重物理爆发 → 猎杀者
                        list.Add(HunterDaggerId);
                        list.Add(QingyanSwordId);
                        list.Add(EagleBowId);
                        break;
                    default: // 刘晓释/维多利娜等普攻系 → 青烟（长剑-朝醉青烟）
                        list.Add(QingyanSwordId);
                        list.Add(HunterDaggerId);
                        list.Add(EagleBowId);
                        break;
                }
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

        // 1. 回血：只买商店即时回复的「回复药」（id 2）；累计买满 3 次后不再买回血
        if (player.SmallPotionPurchased < 3 && me is not null && !me.IsDead
            && me.Stats.Hp < me.Stats.MaxHp * 0.6)
        {
            if (gold >= catalog.GetItem(SmallPotionId).Gold)
                return SmallPotionId;
        }

        // 2. 红月神杖（通用）优先：已有一阶但未升二阶时先攒钱/购买第二次完成升级
        bool ownsRed = OwnsEquipment(player, RedMoonStaffId);
        bool ownsRed2 = OwnsEquipment(player, RedMoonStaffTier2Id);
        if (ownsRed && !ownsRed2)
        {
            int upgradeCost = catalog.GetItem(RedMoonStaffId).Gold;
            return gold >= upgradeCost ? RedMoonStaffId : null;
        }

        // 装备槽最多两件（盒中待穿 + 已穿戴）；满两件不再买新装备
        if (OwnedEquipmentCount(player, catalog) >= 2)
            return null;

        // 3. 按优先级购买第一件尚未拥有且买得起的装备；买不起则攒钱，不降级乱买
        foreach (int candidate in DesiredEquipmentOrder(session, side))
        {
            if (candidate == RedMoonStaffTier2Id) continue;
            if (candidate == RedMoonStaffId)
            {
                if (ownsRed || ownsRed2) continue;
            }
            else if (OwnsEquipment(player, candidate))
            {
                continue;
            }
            int cost = catalog.GetItem(candidate).Gold;
            if (gold < cost)
                return null;
            return candidate;
        }
        return null;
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

    /// <summary>结晶之力分支选择（固定分支 1，简单策略）。</summary>
    public static int ChooseCrystalBranch() => 1;

    /// <summary>复苏选择：有高级复苏胶囊用高级，否则普通，再否则取消。</summary>
    public static ReviveChoice ChooseRevive(BattleSession session, BattleSide side)
    {
        var player = session.Player(side);
        if (player.Box.Contains(6)) return ReviveChoice.UseRevivePlus;
        if (player.Box.Contains(5)) return ReviveChoice.UseRevive;
        return ReviveChoice.Cancel;
    }
}
