using System.Text.Json.Serialization;
using Zytter.Core.Buffs;
using Zytter.Core.Heroes;

namespace Zytter.Core.Battle;

/// <summary>
/// 对局事件流。引擎的一切状态变更都以事件形式广播，
/// 客户端只消费事件做表现（旧版客户端自行模拟全部规则，改由服务器权威 + 事件驱动）。
/// 带 STJ 多态判别，SignalR JSON 传输可直接反序列化为具体子类型。
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(BattleStartedEvent), "battle_started")]
[JsonDerivedType(typeof(RoundLimitChangedEvent), "round_limit_changed")]
[JsonDerivedType(typeof(PhaseChangedEvent), "phase_changed")]
[JsonDerivedType(typeof(RoundStartedEvent), "round_started")]
[JsonDerivedType(typeof(ShopOpenedEvent), "shop_opened")]
[JsonDerivedType(typeof(ActionLockedEvent), "action_locked")]
[JsonDerivedType(typeof(ActionSkippedEvent), "action_skipped")]
[JsonDerivedType(typeof(BasicAttackEvent), "basic_attack")]
[JsonDerivedType(typeof(SkillCastEvent), "skill_cast")]
[JsonDerivedType(typeof(ItemUsedEvent), "item_used")]
[JsonDerivedType(typeof(DamageDealtEvent), "damage_dealt")]
[JsonDerivedType(typeof(HealedEvent), "healed")]
[JsonDerivedType(typeof(MpChangedEvent), "mp_changed")]
[JsonDerivedType(typeof(BuffAppliedEvent), "buff_applied")]
[JsonDerivedType(typeof(BuffRemovedEvent), "buff_removed")]
[JsonDerivedType(typeof(BuffSyncEvent), "buff_sync")]
[JsonDerivedType(typeof(StatusChangedEvent), "status_changed")]
[JsonDerivedType(typeof(HeroDiedEvent), "hero_died")]
[JsonDerivedType(typeof(HeroSwitchedEvent), "hero_switched")]
[JsonDerivedType(typeof(GoldChangedEvent), "gold_changed")]
[JsonDerivedType(typeof(ItemObtainedEvent), "item_obtained")]
[JsonDerivedType(typeof(ItemLostEvent), "item_lost")]
[JsonDerivedType(typeof(EquipmentChangedEvent), "equipment_changed")]
[JsonDerivedType(typeof(HeroStatsSyncEvent), "hero_stats_sync")]
[JsonDerivedType(typeof(LuckRollEvent), "luck_roll")]
[JsonDerivedType(typeof(SkillInfoEvent), "skill_info")]
[JsonDerivedType(typeof(RoundEndedEvent), "round_ended")]
[JsonDerivedType(typeof(CrystalReadyEvent), "crystal_ready")]
[JsonDerivedType(typeof(CrystalChosenEvent), "crystal_chosen")]
[JsonDerivedType(typeof(ControlBlockedEvent), "control_blocked")]
[JsonDerivedType(typeof(PauseStateChangedEvent), "pause_changed")]
[JsonDerivedType(typeof(SurrenderEvent), "surrender")]
[JsonDerivedType(typeof(AutoPlayChangedEvent), "auto_play_changed")]
[JsonDerivedType(typeof(DisconnectedEvent), "disconnected")]
[JsonDerivedType(typeof(BattleEndedEvent), "battle_ended")]
public abstract record BattleEvent(long Seq);

public sealed record BattleStartedEvent(long Seq, int RoundLimit) : BattleEvent(Seq);

/// <summary>回合上限变化（回合延时道具）：只同步新上限，不代表对局重新开始。</summary>
public sealed record RoundLimitChangedEvent(long Seq, int RoundLimit) : BattleEvent(Seq);

public sealed record PhaseChangedEvent(long Seq, BattlePhase Phase, int RemainingSeconds) : BattleEvent(Seq);

public sealed record RoundStartedEvent(long Seq, int Round, int RoundLimit) : BattleEvent(Seq);

public sealed record ShopOpenedEvent(long Seq, BattleSide Side, int GoldGranted, int ShoppingSeconds) : BattleEvent(Seq);

public sealed record ActionLockedEvent(long Seq, BattleSide Side) : BattleEvent(Seq);

public sealed record ActionSkippedEvent(long Seq, BattleSide Side, string Reason) : BattleEvent(Seq);

/// <summary>普攻事件。DodgeThreshold=0 表示防守方无闪避能力；闪避判定为 DodgeRoll &lt; DodgeThreshold。</summary>
public sealed record BasicAttackEvent(long Seq, BattleSide Side, bool Dodged, int DodgeRoll, int DodgeThreshold) : BattleEvent(Seq);

public sealed record SkillCastEvent(long Seq, BattleSide Side, int SkillId, string SkillName, int MpCost) : BattleEvent(Seq);

public sealed record ItemUsedEvent(long Seq, BattleSide Side, int ItemId, string ItemName) : BattleEvent(Seq);

/// <summary>
/// 伤害事件。Source = 伤害来源显示名（普攻/技能名/灼烧/紫月神杖/二阶红月神杖/时光沙漏等），
/// SourceSide = 造成伤害的一方（无来源时为 null）。
/// Amount = 实际扣血量；Overflow = 溢出伤害（本次伤害超过对方剩余生命的部分，仅用于展示完整伤害值）。
/// </summary>
public sealed record DamageDealtEvent(
    long Seq, BattleSide TargetSide, int TargetCombatantId, int Amount, DamageType Type,
    string Source = "", BattleSide? SourceSide = null, int Overflow = 0) : BattleEvent(Seq);

/// <summary>回复事件。Source = 回复来源显示名（光炽剑/学生会的会徽/洁净之灵/商店成长/回复药等）。</summary>
public sealed record HealedEvent(long Seq, BattleSide Side, int CombatantId, int Amount, string Source = "") : BattleEvent(Seq);

public sealed record MpChangedEvent(long Seq, BattleSide Side, int CombatantId, int Delta, string Source = "") : BattleEvent(Seq);

public sealed record BuffAppliedEvent(long Seq, BattleSide Side, int CombatantId, string BuffId, string BuffName, int Stacks, int DurationRounds) : BattleEvent(Seq);

public sealed record BuffRemovedEvent(long Seq, BattleSide Side, int CombatantId, string BuffId, string BuffName) : BattleEvent(Seq);

/// <summary>
/// 服务器权威同步：某方当前全部 Buff 的剩余持续回合（每回合开始广播）。
/// Rounds：buffId → 剩余回合；-1 = 无回合概念（永久/层数型，由其他机制展示）。
/// </summary>
public sealed record BuffSyncEvent(long Seq, BattleSide Side, int CombatantId, Dictionary<string, int> Rounds) : BattleEvent(Seq);

public sealed record StatusChangedEvent(long Seq, BattleSide Side, int CombatantId, CombatStatus Status) : BattleEvent(Seq);

public sealed record HeroDiedEvent(long Seq, BattleSide Side, int CombatantId, string HeroName) : BattleEvent(Seq);

public sealed record HeroSwitchedEvent(long Seq, BattleSide Side, string HeroName, int MaxHp, int MaxMp) : BattleEvent(Seq);

public sealed record GoldChangedEvent(long Seq, BattleSide Side, int Gold, int Delta) : BattleEvent(Seq);

/// <summary>道具盒获得物品。</summary>
public sealed record ItemObtainedEvent(long Seq, BattleSide Side, int ItemId, string ItemName, string Source) : BattleEvent(Seq);

/// <summary>道具盒失去物品。</summary>
public sealed record ItemLostEvent(long Seq, BattleSide Side, int ItemId, string ItemName, string Reason) : BattleEvent(Seq);

/// <summary>装备槽变化（ItemId 为 null 表示脱下）。</summary>
public sealed record EquipmentChangedEvent(long Seq, BattleSide Side, string Slot, int? ItemId) : BattleEvent(Seq);

/// <summary>
/// 英雄属性权威同步（每回合结束由服务器广播双方当前数值）。
/// 客户端以该事件为准校正本地显示，杜绝"界限突破提上限""商店成长加血"等
/// 服务器侧数值变化未同步导致的显示漂移。
/// </summary>
public sealed record HeroStatsSyncEvent(
    long Seq, BattleSide Side, int CombatantId, string HeroName, int HeroId,
    int Hp, int MaxHp, int Mp, int MaxMp,
    double Attack, double Defense, double MagicDefense, double ActionPower) : BattleEvent(Seq);

/// <summary>
/// 幸运数字判定（奕阳 Q/W/E、魔王怒、风之结界 70% 等随机判定）：
/// 掷得 Rolled。Sides=10 时 Rolled ≤ Threshold 即成功；Sides=100（魔王怒）时 Rolled &lt; Threshold（概率百分比）成功。
/// </summary>
public sealed record LuckRollEvent(
    long Seq, BattleSide Side, string SkillName, int Rolled, int Threshold, bool Success, int Sides = 10) : BattleEvent(Seq);

/// <summary>
/// 技能状态信息（供客户端 tooltip 展示）：
/// purity=谢悠涵洁净点；kill_chance=刘晓释魔王怒概率；oracle=维多利娜神谕规则（1普攻/2技能/3放弃）。
/// </summary>
public sealed record SkillInfoEvent(long Seq, BattleSide Side, string Key, int Value) : BattleEvent(Seq);

public sealed record RoundEndedEvent(long Seq, int Round, int NextRound) : BattleEvent(Seq);

public sealed record CrystalReadyEvent(long Seq, BattleSide Side) : BattleEvent(Seq);

public sealed record CrystalChosenEvent(long Seq, BattleSide Side, int Branch, int HeroId = 0, string HeroName = "") : BattleEvent(Seq);

/// <summary>
/// 强控制被抵挡（夜宴之声消耗次数 / 复苏免疫）。
/// SourceName=来源技能名（如冰雪十字），Control=被抵挡的控制类型，Blocker=抵挡来源（夜宴之声/复苏），
/// RemainingUses=夜宴之声抵挡后的剩余次数（0 表示耗尽）或复苏剩余回合数。
/// </summary>
public sealed record ControlBlockedEvent(
    long Seq, BattleSide Side, string SourceName, CombatStatus Control, string Blocker, int RemainingUses = 0) : BattleEvent(Seq);

public sealed record PauseStateChangedEvent(long Seq, BattleSide Side, bool Paused, int RemainingSeconds) : BattleEvent(Seq);

public sealed record SurrenderEvent(long Seq, BattleSide Side) : BattleEvent(Seq);

/// <summary>托管状态变化（开启/关闭自动行动）。</summary>
public sealed record AutoPlayChangedEvent(long Seq, BattleSide Side, bool Enabled) : BattleEvent(Seq);

public sealed record DisconnectedEvent(long Seq, BattleSide Side) : BattleEvent(Seq);

public sealed record BattleEndedEvent(long Seq, BattleSide? Winner, VictoryReason Reason) : BattleEvent(Seq);

/// <summary>胜负原因。</summary>
public enum VictoryReason
{
    /// <summary>对方英雄全部阵亡。</summary>
    Annihilation,

    /// <summary>回合耗尽判定（数量→血量百分比→具体生命→房主）。</summary>
    RoundExhausted,

    /// <summary>对方投降。</summary>
    Surrender,

    /// <summary>对方掉线（旧版 -99 判负）。</summary>
    Disconnect,
}
