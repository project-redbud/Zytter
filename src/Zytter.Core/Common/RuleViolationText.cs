namespace Zytter.Core.Common;

/// <summary>
/// 规则违规原因码 → 玩家可读中文文案。
/// 服务端 Hub / 离线宿主抛出 HubException 前统一调用，避免把英文异常或 SignalR 通用错误文本暴露给界面。
/// 若异常自带中文业务消息（message != reason），优先展示该消息。
/// </summary>
public static class RuleViolationText
{
    public static string Describe(RuleViolationException ex) => Describe(ex.Reason, ex.Message);

    public static string Describe(string reason, string? message = null)
    {
        if (!string.IsNullOrWhiteSpace(message) && !string.Equals(message, reason, StringComparison.Ordinal))
            return message!;

        return reason switch
        {
            // ---- 行动 / 阶段 ----
            "not_action_phase" => "当前不是行动阶段，无法执行该操作",
            "action_already_locked" => "本回合已提交过行动，请等待结算",
            "paused" => "对局已暂停，请等待恢复",
            "pause_only_in_action" => "只能在行动阶段暂停",
            "already_paused" => "对局已处于暂停状态",
            "no_pause_left" => "暂停次数已用完",
            "battle_finished" => "对局已结束",
            "unknown_command" => "未知操作",

            // ---- 行动合法性 ----
            "no_combatant" => "当前没有可操作的英雄",
            "pacified" => "英雄处于【战斗不能】状态，无法普通攻击或使用技能（仍可使用消耗品）",
            "controlled" => "英雄正在受到控制，无法行动",
            "disarmed" => "英雄处于【攻击不能】状态，无法普通攻击",
            "silenced" => "英雄处于【施法不能】状态，无法使用技能",
            "skill_not_available" => "该技能当前不可用",
            "not_enough_mp" => "魔法值不足",
            "chain_q_not_available" => "没有可追加的 Q 技能",
            "chain_q_only_for_ysn_w" => "只有【星辰陨落】可以追加 Q 技能",
            "item_not_usable" => "该物品不能在战斗中使用",
            "item_not_found" => "道具盒中没有该物品",

            // ---- 技能特殊限制 ----
            "no_target" => "当前没有合法目标",
            "bone_breaker_herotime" => "断骨剑需在登场第 2 回合及以后才能使用",
            "bone_breaker_hp" => "生命值不足，无法使用断骨剑",
            "meteor_odd_round_only" => "流星只能在单数回合使用",
            "praise_even_round_only" => "礼赞只能在双数回合使用",
            "praise_active" => "礼赞效果已生效，无法重复使用",
            "hourglass_herotime" => "时光沙漏需在登场第 3 回合及以后才能使用",
            "hourglass_active" => "时光沙漏生效期间无法再次使用",
            "light_sword_active" => "光炽剑效果已生效，无法重复使用",
            "tide_herotime" => "当前登场回合数不足，无法释放该技能",
            "wind_barrier_pending" => "风之结界正在蓄力，无法重复使用",
            "no_purity" => "洁净点不足",
            "hongyue_already_upgraded" => "红月神杖已升级为二阶，无需重复升级",

            // ---- 商店 / 装备 ----
            "not_shop_phase" => "当前不是商店阶段，无法购买",
            "overtime_no_recovery" => "加时赛商店不再出售回复类道具",
            "round_extend_purchased" => "回合延时道具本局已购买过",
            "small_potion_limit" => "回复药本局已购买 3 次",
            "insufficient_gold" => "金币不足",
            "item_box_full" => "道具盒已满",
            "item_not_equipment" => "该物品不是装备",

            // ---- 复苏 / 结晶 / 投降 ----
            "not_prepare_phase" => "当前不是励兵秣马阶段，无法使用复苏胶囊",
            "not_limited" => "当前没有可解除的不良效果，无需使用复苏道具",
            "no_crystal_power" => "当前未激活结晶之力",
            "crystal_already_chosen" => "本回合已经选择过结晶之力",
            "invalid_branch" => "无效的结晶之力分支",
            "surrender_too_early" => "当前还不能投降",

            // ---- 禁选 ----
            "invalid_ban_target" => "该英雄不能禁用",
            "not_your_ban_turn" => "还没轮到你禁用",
            "invalid_pick_target" => "该英雄不能选用",
            "not_your_pick_turn" => "还没轮到你选用",
            "pick_full" => "已选满 3 名英雄",
            "not_ordering_phase" => "当前不是排序阶段",
            "invalid_order" => "出场顺序无效",

            _ => reason,
        };
    }
}
