using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Zytter.Core.Battle;
using Zytter.Core.Common;
using Zytter.Core.Data;
using Zytter.Core.Drafting;
using Zytter.Core.Heroes;

namespace Zytter.Core.Ai;

/// <summary>
/// 单人练习模式的 AI 驱动服务：被禁选/对局循环宿主调用，
/// 把 AiBrain 的启发式决策提交为权威命令（命令在房间门锁内执行，与玩家命令串行）。
/// 持有最小化的每房间状态（当前商店回合已购物标记），确保每个阶段只决策一次。
/// </summary>
public sealed class AiDriver
{
    private readonly GameDataCatalog _catalog = GameDataCatalog.LoadDefault();

    /// <summary>禁选阶段 AI 使用的随机源。默认线程共享；平衡性测试脚本可注入固定种子以复现实验。</summary>
    public Random Rng { get; set; } = Random.Shared;

    /// <summary>(房间, 方) → 已购物的 NextRound（每方每个商店回合只购物一次，同一驱动可同时托管/对战双方）。</summary>
    private readonly ConcurrentDictionary<(Guid RoomId, BattleSide Side), int> _shoppedRound = new();

    /// <summary>
    /// 自动换装护栏：(房间, 方, 回合, 英雄实例) → 本回合已执行的装备变更次数。
    /// 单回合最多 2 次（两个槽位）；即使未来装备评估再出现状态反馈，也不会退化成每 tick 无限互穿。
    /// </summary>
    private readonly ConcurrentDictionary<(Guid RoomId, BattleSide Side, int Round, int CombatantId), int> _equipChanges = new();
    private const int MaxEquipChangesPerRound = 2;

    /// <summary>每个禁选会话本局 AI 选定的体系策略（会话结束自动回收）。</summary>
    private sealed class DraftPlanState
    {
        public AiDraftPlan? Plan;
        public int PivotCount;
        public string LastDecision = "";
    }

    private readonly ConditionalWeakTable<DraftSession, DraftPlanState> _draftPlans = new();

    // ==================== 禁选 ====================

    /// <summary>当前禁选会话 AI 采用的体系策略（供日志/调试/测试读取）。</summary>
    public AiDraftPlan? GetDraftPlan(DraftSession draft) =>
        _draftPlans.TryGetValue(draft, out var state) ? state.Plan : null;

    /// <summary>该会话策略是否发生过动态切换（0 次表示沿用开局体系）。</summary>
    public int GetDraftPivotCount(DraftSession draft) =>
        _draftPlans.TryGetValue(draft, out var state) ? state.PivotCount : 0;

    /// <summary>
    /// 驱动 AI 完成一次禁选决策：按「本局体系（主普攻/主技能 × 主物理/主魔法）→ 动态 BP」选择
    /// 禁用威胁与选用英雄；体系核心被抢/被 Ban 或敌方明显克制时自动切换体系。
    /// </summary>
    public void TickDraft(DraftSession draft, string aiSide)
    {
        if (draft.IsCompleted)
        {
            _draftPlans.Remove(draft);
            return;
        }

        if (draft.Phase == DraftPhase.Acting && draft.CurrentActingSide == aiSide)
        {
            string kind = draft.CurrentActingKind;
            var available = draft.AvailableHeroes;
            var ownPicks = aiSide == "A" ? draft.PicksA : draft.PicksB;
            var enemyPicks = aiSide == "A" ? draft.PicksB : draft.PicksA;

            var state = _draftPlans.GetValue(draft, static _ => new DraftPlanState());
            if (state.Plan is null)
            {
                state.Plan = AiDraftStrategy.ChoosePlan(_catalog, available, ownPicks, enemyPicks, Rng);
            }
            else
            {
                var adapted = AiDraftStrategy.AdaptPlan(_catalog, state.Plan, available, ownPicks, enemyPicks);
                if (adapted != state.Plan)
                {
                    state.Plan = adapted;
                    state.PivotCount++;
                }
            }
            var plan = state.Plan;

            try
            {
                if (kind == "ban")
                {
                    int banId = AiDraftStrategy.ChooseBan(_catalog, plan, available, ownPicks, enemyPicks, Rng);
                    state.LastDecision = $"{plan.DisplayName} Ban {banId}";
                    draft.Ban(aiSide, banId);
                }
                else
                {
                    int pickId = AiDraftStrategy.ChoosePick(_catalog, plan, available, ownPicks, enemyPicks, Rng);
                    state.LastDecision = $"{plan.DisplayName} Pick {pickId}";
                    draft.Pick(aiSide, pickId);
                }
            }
            catch (RuleViolationException)
            {
                // 非法目标兜底：弃权（写 0），避免卡住禁选流程
                if (kind == "ban") draft.Ban(aiSide, 0);
                else draft.Pick(aiSide, 0);
            }
        }
        else if (draft.Phase == DraftPhase.Ordering)
        {
            int[]? order = aiSide == "A" ? draft.OrderA : draft.OrderB;
            if (order is null)
            {
                var picks = aiSide == "A" ? draft.PicksA : draft.PicksB;
                if (picks.Count > 0)
                    draft.SubmitOrder(aiSide, picks.ToArray());
            }
        }
    }

    // ==================== 对局 ====================

    /// <summary>驱动 AI 完成本 tick 的对局决策（复苏/装备/行动/购物/结晶）。</summary>
    public void TickBattle(BattleSession session, BattleSide aiSide, Guid roomId)
    {
        if (session.IsFinished) return;

        switch (session.Phase)
        {
            case BattlePhase.Prepare:
                HandleRevive(session, aiSide);
                break;

            case BattlePhase.Action:
                HandleEquip(session, aiSide, roomId);
                HandleAction(session, aiSide);
                break;

            case BattlePhase.Shop:
                HandleShop(session, aiSide, roomId);
                break;
        }

        HandleCrystal(session, aiSide);
    }

    /// <summary>行动受限/完全行动不能（行动阶段无法自救）时使用复苏胶囊解除不良效果并获得下一回合免控。</summary>
    private static void HandleRevive(BattleSession session, BattleSide aiSide)
    {
        var me = session.Player(aiSide).Current;
        if (me is null || !(me.Status.Has(CombatStatus.Limited) || me.Status.Has(CombatStatus.Incapacitated))) return;

        try
        {
            session.Execute(new ReviveChoiceCommand(aiSide, AiBrain.ChooseRevive(session, aiSide)));
        }
        catch (RuleViolationException) { /* 无复苏道具时忽略 */ }
    }

    /// <summary>行动阶段尝试穿戴最佳装备（必要时替换较弱的一件；穿戴后装备离开道具盒，天然幂等）。</summary>
    private void HandleEquip(BattleSession session, BattleSide aiSide, Guid roomId)
    {
        var combatant = session.Player(aiSide).Current;
        if (combatant is null || combatant.IsDead) return;

        var key = (roomId, aiSide, session.Round, combatant.Id);
        if (_equipChanges.TryGetValue(key, out int changes) && changes >= MaxEquipChangesPerRound)
            return;

        if (AiBrain.ChooseEquip(session, aiSide) is not EquipDecision decision) return;

        try
        {
            session.Execute(new EquipCommand(aiSide, decision.Slot, decision.ItemId));
            _equipChanges[key] = changes + 1;
        }
        catch (RuleViolationException) { /* 槽位/物品变化时忽略 */ }
    }

    /// <summary>行动阶段提交行动：按候选优先级依次尝试，校验失败自动回退。</summary>
    private static void HandleAction(BattleSession session, BattleSide aiSide)
    {
        if (session.HasPendingAction(aiSide)) return;

        foreach (var action in AiBrain.BuildActionCandidates(session, aiSide))
        {
            try
            {
                session.Execute(new SubmitActionCommand(aiSide, action));
                return;
            }
            catch (RuleViolationException)
            {
                // 该候选不合法（魔法不足/被控/目标不符等），尝试下一候选
            }
        }
    }

    /// <summary>商店回合购物：同一商店回合内按优先级连续购买，直到没有想买/买不起的物品。</summary>
    private void HandleShop(BattleSession session, BattleSide aiSide, Guid roomId)
    {
        var key = (roomId, aiSide);
        if (_shoppedRound.TryGetValue(key, out int done) && done == session.NextRound)
            return;

        for (int step = 0; step < 10; step++)
        {
            int? itemId = AiBrain.ChooseShopPurchase(session, aiSide);
            if (itemId is null) break;
            try
            {
                session.Execute(new ShopPurchaseCommand(aiSide, itemId.Value));
            }
            catch (RuleViolationException)
            {
                break; // 金币/限购/阶段变化时停止本轮购物
            }
            catch (GameDataException)
            {
                break;
            }
        }

        _shoppedRound[key] = session.NextRound;
    }

    /// <summary>结晶之力就绪时选择分支（默认分支 1）。</summary>
    private static void HandleCrystal(BattleSession session, BattleSide aiSide)
    {
        var me = session.Player(aiSide).Current;
        if (me is null || me.IsDead) return;
        if (!me.Hero.Crystal || me.CrystalActive) return;
        if (me.HeroTime < 5 && me.MagicDamageDealt < 20) return;

        try
        {
            session.Execute(new CrystalChoiceCommand(aiSide, AiBrain.ChooseCrystalBranch(session, aiSide)));
        }
        catch (RuleViolationException) { /* 已选择时忽略 */ }
    }

    /// <summary>房间清理时释放其状态（双方）。</summary>
    public void Forget(Guid roomId)
    {
        _shoppedRound.TryRemove((roomId, BattleSide.A), out _);
        _shoppedRound.TryRemove((roomId, BattleSide.B), out _);
        foreach (var key in _equipChanges.Keys)
            if (key.RoomId == roomId)
                _equipChanges.TryRemove(key, out _);
    }
}
