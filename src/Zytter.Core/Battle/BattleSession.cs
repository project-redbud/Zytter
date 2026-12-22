using Zytter.Core.Buffs;
using Zytter.Core.Common;
using Zytter.Core.Data;
using Zytter.Core.Economy;
using Zytter.Core.Heroes;
using Zytter.Core.Rules;
using Zytter.Core.Skills;

namespace Zytter.Core.Battle;

/// <summary>对局内命令（客户端意图，服务器权威校验）。</summary>
public abstract record BattleCommand(BattleSide Side);

/// <summary>行动阶段提交行动。</summary>
public sealed record SubmitActionCommand(BattleSide Side, PlayerAction Action) : BattleCommand(Side);

/// <summary>商店购买。</summary>
public sealed record ShopPurchaseCommand(BattleSide Side, int ItemId) : BattleCommand(Side);

/// <summary>装备穿戴/脱下（itemId=0 表示脱下）。</summary>
public sealed record EquipCommand(BattleSide Side, EquipmentSlot Slot, int ItemId) : BattleCommand(Side);

/// <summary>准备阶段行动受限时的复苏选择。</summary>
public sealed record ReviveChoiceCommand(BattleSide Side, ReviveChoice Choice) : BattleCommand(Side);

public enum ReviveChoice
{
    /// <summary>使用复苏胶囊（id 5）。</summary>
    UseRevive,

    /// <summary>使用高级复苏胶囊（id 6）。</summary>
    UseRevivePlus,

    /// <summary>放弃使用，本轮行动受限保留。</summary>
    Cancel,
}

/// <summary>选择结晶之力分支（1/2/3）。</summary>
public sealed record CrystalChoiceCommand(BattleSide Side, int Branch) : BattleCommand(Side);

/// <summary>暂停/解除暂停。</summary>
public sealed record PauseCommand(BattleSide Side, bool Resume) : BattleCommand(Side);

/// <summary>投降（第 13 回合起可用）。</summary>
public sealed record SurrenderCommand(BattleSide Side) : BattleCommand(Side);

/// <summary>开启/关闭托管（由服务器按 AI 决策自动行动、购物、穿戴、复苏与选结晶）。</summary>
public sealed record SetAutoPlayCommand(BattleSide Side, bool Enabled) : BattleCommand(Side);

/// <summary>
/// 权威对局引擎：一场 1v1 对局的全部规则。
/// 客户端只提交 <see cref="BattleCommand"/>，引擎校验并推进状态、产出 <see cref="BattleEvent"/> 流。
/// 随机数全部经 <see cref="IRng"/>（可注入种子确定性重放）。
/// </summary>
public sealed class BattleSession
{
    // ==================== 依赖与静态数据 ====================

    public GameDataCatalog Catalog { get; }
    public BattleConfig Config { get; }
    public IRng Rng { get; }

    public BuffEffectRegistry BuffEffects { get; } = new();
    public SkillEffectRegistry SkillEffects { get; } = new();
    public ItemEffectRegistry ItemEffects { get; } = new();

    // ==================== 玩家与回合状态 ====================

    public BattlePlayer PlayerA { get; }
    public BattlePlayer PlayerB { get; }

    public BattlePlayer Player(BattleSide side) => side == BattleSide.A ? PlayerA : PlayerB;
    public BattlePlayer Opponent(BattleSide side) => Player(side.Opponent());

    public BattlePhase Phase { get; private set; } = BattlePhase.Warmup;
    public double PhaseRemainingSeconds { get; private set; }

    /// <summary>战斗回合 r（1 起，商店回合不计数）。</summary>
    public int Round { get; private set; }

    /// <summary>循环计数 nextround（与战斗回合同步推进；商店在对应战斗回合开始前开启，不额外消耗回合数）。</summary>
    public int NextRound { get; private set; }

    /// <summary>回合上限（初始 35，延时道具 +5）。</summary>
    public int RoundLimit { get; private set; }

    /// <summary>回合结束标记 rend（每次结算后 +1，用于紫月/风之结界等延时机制）。</summary>
    public int Rend { get; private set; }

    /// <summary>商店成长等级（0~4，商店回合 6/13/20/27 各 +1）。</summary>
    public int GrowthLevel { get; private set; }

    public bool IsPaused { get; private set; }
    public BattleSide? PauseOwner { get; private set; }
    public double PauseRemainingSeconds { get; private set; }

    public bool IsFinished => Phase == BattlePhase.Ended;
    public BattleSide? Winner { get; private set; }
    public VictoryReason? WinReason { get; private set; }

    /// <summary>双方托管状态（玩家可随时开启/关闭；开启后由 AiDriver 每拍驱动该方）。</summary>
    private readonly Dictionary<BattleSide, bool> _autoPlay = new()
    {
        [BattleSide.A] = false,
        [BattleSide.B] = false,
    };

    /// <summary>该方当前是否处于托管状态。</summary>
    public bool IsAutoPlay(BattleSide side) => _autoPlay[side];

    /// <summary>掉线后由服务器代为托管（重连时自动取消托管、交还操作权）。</summary>
    private readonly HashSet<BattleSide> _autoDisconnected = new();

    private readonly HashSet<BattleSide> _disconnected = new();

    /// <summary>该方当前是否处于掉线重连等待状态。</summary>
    public bool IsDisconnected(BattleSide side) => _disconnected.Contains(side);

    private readonly Dictionary<BattleSide, PlayerAction?> _pendingActions = new();
    private readonly List<BattleEvent> _log = new();

    // ===== 行动结算分拍（先手立即结算，后手延迟结算；阵亡后延迟 2 秒再换人/判负） =====
    private readonly List<BattleSide> _resolveOrder = new();
    private int _resolveCursor;
    private double _resolveElapsed;
    private bool _resolvePostEffectsDone;
    private readonly Dictionary<BattleSide, double> _deathDueAt = new();
    private long _seq;
    private int _combatantSeq;

    /// <summary>本局已创建的战斗单位（含已阵亡/换下），供灼烧等延时效果回溯原施法者。</summary>
    private readonly Dictionary<int, Combatant> _combatantsById = new();

    /// <summary>紫月神杖延时伤害队列（每项：施放方 + 施法者实例 + 剩余 rend 计数，到期对敌方当前英雄结算）。</summary>
    private readonly List<ZiyuePending> _ziyuePendings = new();

    private sealed class ZiyuePending
    {
        public required BattleSide Side { get; init; }
        /// <summary>触发该被动的施法者实例 Id；期间阵亡/换下则不再结算（新英雄不继承）。</summary>
        public required int AttackerId { get; init; }
        public int RendsRemaining { get; set; }
    }

    /// <summary>风之结界"行动受限"待生效队列（rend 到达时对目标生效）。</summary>
    private readonly List<WindBarrierPending> _windBarrierPendings = new();

    private sealed class WindBarrierPending
    {
        public required BattleSide VictimSide { get; init; }
        public int TriggerRend { get; init; }
    }

    /// <summary>新星冲刺（杨圣诺Q）护甲偷取待生效队列。</summary>
    private readonly List<StarRushPending> _starRushPendings = new();

    private sealed class StarRushPending
    {
        public required BattleSide CasterSide { get; init; }
        public required BattleSide VictimSide { get; init; }
        /// <summary>施放时施法者实例 Id（期间阵亡换人则不再偷取/归还，避免误改新英雄属性）。</summary>
        public required int CasterId { get; init; }
        /// <summary>施放时目标实例 Id（期间阵亡换人则取消偷取；归还阶段只作用于原目标）。</summary>
        public required int VictimId { get; init; }
        public int ApplyRend { get; init; }
        public int RestoreRend { get; init; }
        public int Stolen { get; set; }
    }

    public IReadOnlyList<BattleEvent> Log => _log;

    /// <summary>事件发布钩子：服务器订阅以实时广播；日志始终记录（供回放/断线补发）。</summary>
    public event Action<BattleEvent>? EventEmitted;

    public BattleSession(
        GameDataCatalog catalog,
        BattleConfig config,
        IRng rng,
        IReadOnlyList<HeroDefinition> rosterA,
        IReadOnlyList<HeroDefinition> rosterB)
    {
        if (rosterA.Count == 0 || rosterB.Count == 0)
            throw new GameDataException("双方英雄名单不能为空");
        if (rosterA.Count > 3 || rosterB.Count > 3)
            throw new GameDataException("英雄名单最多 3 名");

        Catalog = catalog;
        Config = config;
        Rng = rng;
        RoundLimit = config.InitialRoundLimit;

        PlayerA = new BattlePlayer { Side = BattleSide.A, Roster = rosterA, PausesLeft = config.PauseTimes };
        PlayerB = new BattlePlayer { Side = BattleSide.B, Roster = rosterB, PausesLeft = config.PauseTimes };

        PlayerA.Current = CreateCombatant(BattleSide.A, rosterA[0]);
        PlayerB.Current = CreateCombatant(BattleSide.B, rosterB[0]);

        // 注册效果管线：36 技能 + Buff + 物品
        Skills.SkillEffectsInstaller.Install(this);
        Buffs.BuffEffectsInstaller.Install(this);
        Items.ItemEffectsInstaller.Install(this);
    }

    // ==================== 事件流 ====================

    public long NextSeq() => ++_seq;

    public void Emit(BattleEvent e)
    {
        _log.Add(e);
        EventEmitted?.Invoke(e);
    }

    /// <summary>驱动 Buff 挂点：遍历宿主 Buff 容器中已注册的 Buff 效果（可指定单个实例）。</summary>
    public void ExecuteBuffs(BuffHook hook, BuffContext ctx, BuffInstance? only = null)
    {
        IEnumerable<BuffInstance> buffs = only is null ? ctx.Self.Buffs.All.ToList() : new[] { only };
        foreach (var buff in buffs)
        {
            BuffEffects.Get(buff.Definition.Id)?.Handle(hook, buff, ctx);
        }
    }

    /// <summary>统一 Buff 施加入口：应用实例 + 触发 Applied 挂点 + 广播事件。</summary>
    public BuffInstance ApplyBuff(Combatant target, Data.BuffDefinition definition, int stacks, int durationRounds, BuffApplyMode mode = BuffApplyMode.Refresh)
    {
        var buff = target.Buffs.Apply(definition, stacks, durationRounds, mode);
        ExecuteBuffs(BuffHook.Applied, new BuffContext { Session = this, Self = target }, buff);
        // 事件携带展示用剩余回合（控制/时光沙漏/神谕等无回合概念的 Buff 也给出正确倒计时，施加瞬间即正确）
        Emit(new BuffAppliedEvent(NextSeq(), target.Side, target.Id, definition.Id, definition.Name, buff.Stacks, BuffDisplayRounds(target, buff)));
        return buff;
    }

    /// <summary>统一 Buff 移除入口：移除实例 + 触发 Removed 挂点 + 广播事件。</summary>
    public bool RemoveBuff(Combatant target, string buffId)
    {
        var buff = target.Buffs.Get(buffId);
        if (buff is null || !target.Buffs.Remove(buffId)) return false;
        ExecuteBuffs(BuffHook.Removed, new BuffContext { Session = this, Self = target }, buff);
        Emit(new BuffRemovedEvent(NextSeq(), target.Side, target.Id, buffId, Catalog.GetBuff(buffId).Name));
        return true;
    }

    // ==================== 生命周期 ====================

    /// <summary>开始对局（热身 20 秒）。</summary>
    public void Start()
    {
        Emit(new BattleStartedEvent(NextSeq(), RoundLimit));
        SetPhase(BattlePhase.Warmup, Config.WarmupSeconds);
    }

    /// <summary>推进时间（服务器按固定节拍调用）。</summary>
    public void Tick(double deltaSeconds)
    {
        if (IsFinished) return;

        if (IsPaused)
        {
            PauseRemainingSeconds -= deltaSeconds;
            if (PauseRemainingSeconds <= 0)
                ResumePause(PauseOwner ?? BattleSide.A);
            return;
        }

        // 兵戎相见独立分拍推进：先手立即执行、后手延迟执行、阵亡延迟换人/终局
        if (Phase == BattlePhase.Resolving)
        {
            TickResolving(deltaSeconds);
            return;
        }

        PhaseRemainingSeconds -= deltaSeconds;
        if (PhaseRemainingSeconds > 0) return;

        switch (Phase)
        {
            case BattlePhase.Warmup:
                NextRound = 1;
                ContinueRounds();
                break;
            case BattlePhase.Shop:
                CloseShop();
                break;
            case BattlePhase.Prepare:
                BeginActionPhase();
                break;
            case BattlePhase.Action:
                FinalizeActions();
                break;
        }
    }

    private void SetPhase(BattlePhase phase, double seconds)
    {
        Phase = phase;
        PhaseRemainingSeconds = seconds;
        Emit(new PhaseChangedEvent(NextSeq(), phase, (int)Math.Ceiling(seconds)));
    }

    /// <summary>进入下一轮循环：商店回合开商店，否则开新战斗回合。</summary>
    private void ContinueRounds()
    {
        if (IsFinished) return;

        if (Config.IsShopRound(NextRound))
        {
            OpenShop();
        }
        else
        {
            StartRound();
        }
    }

    private void StartRound()
    {
        Round++;
        foreach (var side in new[] { BattleSide.A, BattleSide.B })
        {
            var c = Player(side).Current;
            if (c is not null) c.HeroTime++;
        }

        // discountbuff：回合开始 Buff 倒计时与触发
        foreach (var side in new[] { BattleSide.A, BattleSide.B })
        {
            var combatant = Player(side).Current;
            if (combatant is null) continue;

            var expired = combatant.Buffs.TickTurnStart();
            foreach (var buff in expired)
            {
                Emit(new BuffRemovedEvent(NextSeq(), side, combatant.Id, buff.Definition.Id, buff.Definition.Name));
                ExecuteBuffs(BuffHook.Removed, new BuffContext { Session = this, Self = combatant }, buff);
            }
            ExecuteBuffs(BuffHook.TurnStart, new BuffContext { Session = this, Self = combatant });
        }

        Emit(new RoundStartedEvent(NextSeq(), Round, RoundLimit));
        EmitBuffSync();

        // 励兵秣马：任一方行动受限/完全行动不能（行动阶段无法自救）→ 10 秒复苏询问窗口，否则 3 秒
        bool anyLimited = PlayerA.Current is { } curA && (curA.Status.Has(CombatStatus.Limited) || curA.Status.Has(CombatStatus.Incapacitated))
                       || PlayerB.Current is { } curB && (curB.Status.Has(CombatStatus.Limited) || curB.Status.Has(CombatStatus.Incapacitated));
        SetPhase(BattlePhase.Prepare, anyLimited ? Config.PrepareLimitedSeconds : Config.PrepareSeconds);
        // 回合开始（含第一回合）立刻广播权威属性：避免面板/普攻文本沿用旧值直到回合结束
        EmitBothStatsSync();
    }

    private void OpenShop()
    {
        // 商店成长仅在 6/13/20/27 四个回合触发一次（heroup 计数每回合 +1，
        // 双方共享；此前在双方循环里各自 +1 导致计数翻倍、20/27 成长被跳过）
        bool growThisRound = GrowthLevel < 4 && new[] { 6, 13, 20, 27 }.Contains(NextRound);

        foreach (var side in new[] { BattleSide.A, BattleSide.B })
        {
            var player = Player(side);
            int grant = NextRound < Config.InitialRoundLimit ? Config.ShopEarlyGold : Config.ShopLateGold;
            player.Wallet.Add(grant);
            Emit(new GoldChangedEvent(NextSeq(), side, player.Wallet.Gold, grant));
            int shopping = NextRound < Config.InitialRoundLimit ? Config.ShopSeconds : Config.ShopOvertimeSeconds;
            Emit(new ShopOpenedEvent(NextSeq(), side, grant, shopping));

            if (growThisRound)
                ApplyGrowth(side, player);
        }
        if (growThisRound)
        {
            GrowthLevel++;
            EmitBothStatsSync(); // 成长加生命上限/物减后立即刷新面板
        }
        SetPhase(BattlePhase.Shop, NextRound < Config.InitialRoundLimit ? Config.ShopSeconds : Config.ShopOvertimeSeconds);
    }

    /// <summary>商店成长：当前英雄 +生命上限/+5% 物理减免，同时回复等量生命（原版 heroup 行为）。</summary>
    private void ApplyGrowth(BattleSide side, BattlePlayer player)
    {
        int hpBonus = GrowthLevel switch { 0 => 4, 1 => 4, 2 => 5, 3 => 5, _ => 0 };
        var current = player.Current;
        if (current is null) return;

        current.Stats.AddMaxHp(hpBonus);
        // 上限提升的同一时刻回复对应生命值（满血时同步抬升当前生命，残血时也会等量回复）
        int actual = current.Stats.AddHp(hpBonus);
        if (actual > 0)
            Emit(new HealedEvent(NextSeq(), side, current.Id, actual, "商店成长"));
        current.Stats.AddPhysicalDamageReduction(0.05);
    }

    private void CloseShop()
    {
        // 原版商店回合与当次战斗回合共用同一个 nextround：商店结束后直接进行该回合战斗，不额外消耗回合数
        StartRound();
    }

    // ==================== 行动阶段 ====================

    private void BeginActionPhase()
    {
        _pendingActions.Clear();
        SetPhase(BattlePhase.Action, Config.ActionSeconds);

        // 完全行动不能/行动受限未解除 → 自动放弃本轮行动
        foreach (var side in new[] { BattleSide.A, BattleSide.B })
        {
            var c = Player(side).Current;
            if (c is null) continue;
            if (c.Status.Has(CombatStatus.Incapacitated) || c.Status.Has(CombatStatus.Limited))
            {
                _pendingActions[side] = new SkipAction();
                Emit(new ActionSkippedEvent(NextSeq(), side, "control_status"));
            }
        }

        // 双方均无法行动 → 立即结算（对应原版"双方都决定后行动阶段提前结束"）
        if (_pendingActions.Count == 2)
        {
            PhaseRemainingSeconds = 0;
            FinalizeActions();
        }
    }

    private void FinalizeActions()
    {
        foreach (var side in new[] { BattleSide.A, BattleSide.B })
        {
            if (!_pendingActions.ContainsKey(side))
            {
                _pendingActions[side] = new SkipAction();
                Emit(new ActionSkippedEvent(NextSeq(), side, "timeout"));
            }
        }
        ResolveRound();
    }

    private void ResolveRound()
    {
        SetPhase(BattlePhase.Resolving, Config.ResolveSeconds);

        // 1. 行动排序：先手特权层级 → 行动力 → 平手时按回合交替先手
        //    （奇数战斗回合 A 方先手、偶数战斗回合 B 方先手，避免房主固定先手优势）
        var tieFirst = Round % 2 == 1 ? BattleSide.A : BattleSide.B;
        var order = new[] { BattleSide.A, BattleSide.B }
            .OrderByDescending(side => PriorityOf(side))
            .ThenByDescending(side => EffectiveActionPower(side))
            .ThenBy(side => side == tieFirst ? 0 : 1)
            .ToList();

        // 2. 分拍执行：第一位立即结算，第二位延迟 SecondActionDelaySeconds 再结算（展示先手结果）
        _resolveOrder.Clear();
        _resolveOrder.AddRange(order);
        _resolveCursor = 0;
        _resolveElapsed = 0;
        _resolvePostEffectsDone = false;
        _deathDueAt.Clear();

        if (_resolveOrder.Count > 0)
        {
            _resolveCursor = 1;
            ExecuteResolveAction(_resolveOrder[0]);
            AnnounceAndScheduleDeadHeroes();
        }
        else
        {
            _resolvePostEffectsDone = true;
        }
    }

    /// <summary>兵戎相见分拍推进：后手延迟动作、结算后机制、阵亡延迟换人、回合收尾。</summary>
    private void TickResolving(double deltaSeconds)
    {
        _resolveElapsed += deltaSeconds;
        PhaseRemainingSeconds -= deltaSeconds;

        // 1. 后手动作到点：延迟结算第二位（若其已阵亡则跳过）
        while (_resolveCursor < _resolveOrder.Count
               && _resolveElapsed >= Config.SecondActionDelaySeconds)
        {
            var side = _resolveOrder[_resolveCursor++];
            ExecuteResolveAction(side);
            AnnounceAndScheduleDeadHeroes();
            break; // 最多两人，后手执行完即止
        }

        // 2. 双方动作均已执行 → 结算后机制（灼烧/沙漏/风结界/偷甲/结晶/紫月/rend++），只执行一次
        if (_resolveCursor >= _resolveOrder.Count && !_resolvePostEffectsDone)
        {
            _resolvePostEffectsDone = true;
            BurnTicks();
            HourglassCountdowns();
            ProcessWindBarrierPendings();
            ProcessStarRushPendings();
            CrystalChecks();
            ProcessZiyuePendings();
            Rend++;
            ClearExpiredControls();
            ExpireLiberationStacks();
            AnnounceAndScheduleDeadHeroes();
            EmitBothStatsSync(); // 灼烧/沙漏/状态到期/解放层数到期等后机制结算后立即刷新
        }

        // 3. 阵亡延迟到点 → 换人上场或判定终局（让对方有充分时间看到阵亡信息）
        ResolveDueDeaths();

        // 4. 兵戎相见倒计时结束且无待处理动作/阵亡 → 进入偃革倒戈
        if (PhaseRemainingSeconds <= 0
            && _resolveCursor >= _resolveOrder.Count
            && _resolvePostEffectsDone
            && _deathDueAt.Count == 0)
        {
            if (!IsFinished)
                EndRoundAndContinue();
        }
    }

    private void ExecuteResolveAction(BattleSide side)
    {
        if (IsFinished) return;
        var actor = Player(side).Current;
        if (actor is null || actor.IsDead)
        {
            Emit(new ActionSkippedEvent(NextSeq(), side, "dead"));
            return;
        }
        // 行动在提交时合法，但可能在结算前因对方先手伤害/状态变化失效（如断骨剑自损后血量不足）：
        // 此时按放弃行动处理，避免单个非法动作把整场对局的结算循环打断。
        try
        {
            ExecuteAction(side, _pendingActions.GetValueOrDefault(side) ?? new SkipAction());
        }
        catch (RuleViolationException ex)
        {
            Emit(new ActionSkippedEvent(NextSeq(), side, ex.Reason));
        }
        EmitBothStatsSync(); // 技能/Buff/状态施加后立即刷新双方属性面板
    }

    private int PriorityOf(BattleSide side)
    {
        var action = _pendingActions.TryGetValue(side, out var a) ? a : null;
        if (action is not CastSkillAction cast) return 0;
        var combatant = Player(side).Current;
        if (combatant is null) return 0;
        var skill = combatant.GetSkill(cast.Slot);
        if (skill is null) return 0;
        var effect = SkillEffects.Get(skill.Definition.Effect);
        return effect.GetPriorityTier(new SkillCastContext
        {
            Session = this,
            Caster = combatant,
            Target = Opponent(side).Current,
            Slot = cast.Slot,
            Runtime = skill,
        });
    }

    private double EffectiveActionPower(BattleSide side) =>
        Player(side).Current is { } c ? StatsResolver.ActionPower(this, c) : 0;

    // ==================== 行动执行 ====================

    private void ExecuteAction(BattleSide side, PlayerAction action)
    {
        var combatant = Player(side).Current!;
        var enemy = Opponent(side).Current;

        switch (action)
        {
            case BasicAttackAction:
                if (enemy is not null)
                    DamageCalculator.BasicAttack(this, combatant, enemy);
                break;

            case CastSkillAction cast:
                CastSkill(side, combatant, cast.Slot, enemy, cast.ChainQ);
                break;

            case UseItemAction use:
                UseItem(side, combatant, use.ItemId);
                break;

            case SkipAction:
                Emit(new ActionSkippedEvent(NextSeq(), side, "give_up"));
                break;
        }
    }

    private void CastSkill(BattleSide side, Combatant caster, SkillSlot slot, Combatant? target, bool chainQ = false)
    {
        var runtime = caster.GetSkill(slot) ?? throw new RuleViolationException("skill_not_available");
        var effect = SkillEffects.Get(runtime.Definition.Effect);
        var ctx = new SkillCastContext { Session = this, Caster = caster, Target = target, Slot = slot, Runtime = runtime };
        effect.Validate(ctx);

        // 统一扣蓝（原版：结算时先扣蓝再执行效果）
        caster.Stats.AddMp(-runtime.Definition.Mp);
        Emit(new SkillCastEvent(NextSeq(), side, runtime.Definition.Id, runtime.Definition.Name, runtime.Definition.Mp));

        string? previousSkill = _activeSkillName;
        _activeSkillName = runtime.Definition.Name;
        try
        {
            effect.Execute(ctx);
        }
        finally
        {
            _activeSkillName = previousSkill;
        }

        // 星辰陨落追加 Q：扣 Q 耗蓝并执行 Q 效果
        if (chainQ)
        {
            var q = caster.GetSkill(SkillSlot.Q)!;
            caster.Stats.AddMp(-q.Definition.Mp);
            Emit(new SkillCastEvent(NextSeq(), side, q.Definition.Id, q.Definition.Name, q.Definition.Mp));
            var qCtx = new SkillCastContext { Session = this, Caster = caster, Target = target, Slot = SkillSlot.Q, Runtime = q };
            string? previousSkill2 = _activeSkillName;
            _activeSkillName = q.Definition.Name;
            try
            {
                SkillEffects.Get(q.Definition.Effect).Execute(qCtx);
            }
            finally
            {
                _activeSkillName = previousSkill2;
            }
        }
    }

    private void UseItem(BattleSide side, Combatant user, int itemId)
    {
        var player = Player(side);
        var def = Catalog.GetItem(itemId);
        if (def.Kind != ItemKind.Consumable || itemId < 3 || itemId > 12)
            throw new RuleViolationException("item_not_usable", $"物品 {def.Name} 不能在战斗中使用");

        if (!player.Box.Contains(itemId))
            throw new RuleViolationException("item_not_found", $"道具盒中没有 {def.Name}");

        player.Box.Remove(itemId);
        EmitItemLost(side, itemId, "use");
        Emit(new ItemUsedEvent(NextSeq(), side, itemId, def.Name));

        var effect = ItemEffects.Get(def.Effect);
        if (effect is null)
            throw new GameDataException($"消耗品效果 {def.Effect} 未注册");
        effect.Use(new ItemContext { Session = this, User = user, ItemId = itemId });
    }

    // ==================== 结算后机制 ====================

    /// <summary>
    /// 灼烧 tick：双方各自结算，伤害来源为对面英雄（其 yyE 加成与魔穿）。
    /// 装备被动（紫月/二阶红月）按设计只在「自己造成伤害」时触发：灼烧的装备被动归属**原施法者（奕阳）**，
    /// 施法者阵亡/换下后不再触发，也不会触发承伤者的装备被动。
    /// </summary>
    private void BurnTicks()
    {
        foreach (var side in new[] { BattleSide.A, BattleSide.B })
        {
            var victim = Player(side).Current;
            if (victim is null) continue;
            double stacks = victim.State.GetValueOrDefault("burn_stacks");
            if (stacks <= 0) continue;

            int casterId = (int)victim.State.GetValueOrDefault("burn_caster");
            victim.State["burn_stacks"] = stacks - 1;
            if (stacks - 1 <= 0)
            {
                RemoveBuff(victim, "burn");
                victim.State.Remove("burn_caster");
            }

            // 灼烧原施法者（奕阳）：只在其仍存活且在场时才承接本次灼烧的装备被动
            Combatant? originalCaster = casterId > 0 && _combatantsById.TryGetValue(casterId, out var found)
                ? found
                : null;
            bool casterOnField = originalCaster is not null && !originalCaster.IsDead
                                 && Player(originalCaster.Side).Current?.Id == originalCaster.Id;

            var source = Opponent(side).Current;
            if (source is not null && !source.IsDead && !victim.IsDead)
            {
                // 伤害来源属性取对方（其 yyE 加成与魔穿）
                double bonus = source.GetSkill(SkillSlot.E)?.GetState("magic_bonus") ?? 0;
                int d = DamageCalculator.ComputeMagicDamage(this, source, victim, (int)(5 + bonus));

                // 洁净点 → 禁卫军 → 时光沙漏（原版灼烧链）
                var q = victim.Hero.Id == 7 ? victim.GetSkill(SkillSlot.Q) : null;
                if (q is not null)
                {
                    double purity = Math.Min(8, q.GetState("purity") + d);
                    q.SetState("purity", purity);
                    q.Definition = q.Definition with { Mp = (int)purity };
                }
                if (victim.GetSkill(SkillSlot.R)?.GetState("guards") is > 0)
                {
                    double guards = victim.GetSkill(SkillSlot.R)!.GetState("guards") - 1;
                    victim.GetSkill(SkillSlot.R)!.SetState("guards", guards);
                    d = Math.Max(0, d - Math.Min(4, d));
                    if (guards <= 0)
                        Emit(new BuffRemovedEvent(NextSeq(), side, victim.Id, "princess_order", "公主号令"));
                    EmitSkillInfo(side, "guards", (int)guards); // 灼烧消耗禁卫军同样同步剩余数量
                }
                if (victim.Buffs.Get("hourglass") is { } hourglass)
                {
                    hourglass.V1 += d;
                    d = 0;
                }

                if (d > 0)
                {
                    // 灼烧伤害同样计入来源英雄/队伍的造成伤害统计（修复此前只扣血不入账，
                    // 导致奕阳 Rating/伤害统计偏低、DamageDealt≥20 的结晶解锁被推迟）
                    int before = victim.Stats.Hp;
                    victim.Stats.AddHp(-d);
                    int dealt = before - victim.Stats.Hp;
                    if (dealt > 0)
                    {
                        source.DamageDealt += dealt;
                        source.MagicDamageDealt += dealt; // 灼烧为魔法伤害，计入结晶激活累计
                        Player(source.Side).TotalDamageDealt += dealt;
                        Player(victim.Side).TotalDamageTaken += dealt;
                    }
                    int overflow = Math.Max(0, d - dealt);
                    Emit(new DamageDealtEvent(NextSeq(), side, victim.Id, dealt, DamageType.Magical, "灼烧", source.Side, overflow));
                }
                else
                {
                    // 灼烧被魔抗/禁卫军/沙漏抵消为 0 时也记录一条伤害日志
                    Emit(new DamageDealtEvent(NextSeq(), side, victim.Id, 0, DamageType.Magical, "灼烧", source.Side));
                }

                // 紫月/二阶红月：只在原施法者（奕阳）存活在场且自己佩戴时追加（自己造成伤害触发）
                if (casterOnField && originalCaster is not null && !victim.IsDead)
                {
                    if (originalCaster.Equipment.IsWorn(27))
                        ProcRedMoon(originalCaster, victim);
                    if (originalCaster.Equipment.IsWorn(13))
                        ScheduleZiyue(originalCaster, victim);
                }
            }
        }
    }

    /// <summary>时光沙漏倒计时：到期自然释放 160%，未累计伤害则破碎。</summary>
    private void HourglassCountdowns()
    {
        foreach (var side in new[] { BattleSide.A, BattleSide.B })
        {
            var holder = Player(side).Current;
            if (holder is null) continue;
            var buff = holder.Buffs.Get("hourglass");
            if (buff is null) continue;

            double rounds = holder.State.GetValueOrDefault("hourglass_rounds");
            rounds--;
            holder.State["hourglass_rounds"] = rounds;

            if (rounds > 0) continue;

            ReleaseHourglass(side, holder, buff, 1.6);
        }
    }

    /// <summary>释放时光沙漏：累计伤害 × 倍率 - 魔抗削减，走完整魔法链。</summary>
    private void ReleaseHourglass(BattleSide holderSide, Combatant holder, BuffInstance buff, double factor)
    {
        holder.Buffs.Remove("hourglass");
        holder.State.Remove("hourglass_rounds");
        Emit(new BuffRemovedEvent(NextSeq(), holderSide, holder.Id, "hourglass", "时光沙漏"));

        var enemy = Opponent(holderSide).Current;
        if (enemy is null || enemy.IsDead) return;

        if (buff.V1 > 0)
        {
            double app = StatsResolver.MagicPenetration(this, holder);
            double enemyAdf = StatsResolver.MagicDefense(this, enemy);
            int d = Math.Max(0, (int)Math.Round(buff.V1 * factor - ((1 - app) * enemyAdf)));
            DamageCalculator.Magic(this, holder, enemy, d, isEquipmentPassive: false, source: "时光沙漏");
        }
    }

    /// <summary>风之结界"行动受限"待生效队列。</summary>
    private void ProcessWindBarrierPendings()
    {
        foreach (var pending in _windBarrierPendings.ToList())
        {
            if (Rend + 1 < pending.TriggerRend) continue;
            _windBarrierPendings.Remove(pending);

            var victim = Player(pending.VictimSide).Current;
            if (victim is null || victim.IsDead) continue;

            TryApplyControl(victim, CombatStatus.Limited, "风之结界");

            // 解除施法者的"结界挂起"标记（挂起期间不可再放风之结界）
            var caster = Opponent(pending.VictimSide).Current;
            caster?.GetSkill(Data.SkillSlot.W)?.SetState("pending", 0);
        }
    }

    /// <summary>
    /// 新星冲刺偷甲：原版「下个回合偷取对方至多 3 点物理护甲」仅持续 1 个完整回合。
    /// 第 r 回合施放 → 第 r 回合结算末生效（第 r+1 回合全程生效），第 r+1 回合结算末归还并移除 Buff。
    /// 待生效/生效期间任一方阵亡换人：偷取取消或只归还给仍在场的原英雄，不触碰新上场英雄。
    /// </summary>
    public void ScheduleStarRush(BattleSide casterSide)
    {
        var caster = Player(casterSide).Current;
        var victim = Opponent(casterSide).Current;
        if (caster is null || victim is null) return;

        _starRushPendings.Add(new StarRushPending
        {
            CasterSide = casterSide,
            VictimSide = casterSide.Opponent(),
            CasterId = caster.Id,
            VictimId = victim.Id,
            ApplyRend = Rend + 1,
            RestoreRend = Rend + 2,
        });
    }

    /// <summary>风之结界 70% 追加的行动受限：完全行动不能后的下一个回合结算末生效。</summary>
    public void ScheduleWindBarrier(BattleSide victimSide)
    {
        _windBarrierPendings.Add(new WindBarrierPending
        {
            VictimSide = victimSide,
            TriggerRend = Rend + 3,
        });
    }

    private void ProcessStarRushPendings()
    {
        foreach (var pending in _starRushPendings.ToList())
        {
            var caster = Player(pending.CasterSide).Current;
            var victim = Player(pending.VictimSide).Current;
            bool casterSame = caster is not null && caster.Id == pending.CasterId && !caster.IsDead;
            bool victimSame = victim is not null && victim.Id == pending.VictimId && !victim.IsDead;

            if (pending.Stolen == 0)
            {
                if (Rend + 1 < pending.ApplyRend) continue;

                if (casterSame && victimSame)
                {
                    int stolen = (int)Math.Min(StatsResolver.Defense(this, victim!), 3);
                    if (stolen > 0)
                    {
                        caster!.Stats.AddDefense(stolen);
                        victim!.Stats.AddDefense(-stolen);
                        pending.Stolen = stolen;
                        var stealDef = Catalog.GetBuff("star_rush_steal");
                        caster.Buffs.Apply(stealDef, 1, -1);
                        Emit(new BuffAppliedEvent(NextSeq(), caster.Side, caster.Id, stealDef.Id, stealDef.Name, 1, -1));
                        var stolenDef = Catalog.GetBuff("star_rush_stolen");
                        victim.Buffs.Apply(stolenDef, 1, -1);
                        Emit(new BuffAppliedEvent(NextSeq(), victim.Side, victim.Id, stolenDef.Id, stolenDef.Name, 1, -1));
                        continue;
                    }
                }
                // 无甲可偷，或施法者/目标已阵亡换人：取消本次偷取
                _starRushPendings.Remove(pending);
            }
            else if (Rend + 1 >= pending.RestoreRend)
            {
                // 归还并移除 Buff：只作用于仍在场的原施法者/原目标，
                // 阵亡换人后绝不对新上场的英雄增减护甲（旧实现按“当前英雄”操作会永久改错数值）
                if (casterSame)
                {
                    caster!.Stats.AddDefense(-pending.Stolen);
                    caster.Buffs.Remove("star_rush_steal");
                }
                if (victimSame)
                {
                    victim!.Stats.AddDefense(pending.Stolen);
                    victim.Buffs.Remove("star_rush_stolen");
                }
                _starRushPendings.Remove(pending);
            }
        }
    }

    /// <summary>解放真名逐层到期扣回（每层独立 10 回合）。</summary>
    private void ExpireLiberationStacks()
    {
        foreach (var side in new[] { BattleSide.A, BattleSide.B })
        {
            var combatant = Player(side).Current;
            if (combatant is null) continue;
            var buff = combatant.Buffs.Get("liberation");
            if (buff is null) continue;

            int expired = buff.StackExpiryRends.RemoveAll(r => r <= Rend);
            if (expired <= 0) continue;

            buff.Stacks -= expired;
            if (buff.Stacks <= 0)
                RemoveBuff(combatant, "liberation");
        }
    }

    /// <summary>清除到期控制状态（原版"持续至 rend==r+2"语义：施加于 r 回合结算，r+1 回合末解除）。</summary>
    private void ClearExpiredControls()
    {
        foreach (var side in new[] { BattleSide.A, BattleSide.B })
        {
            var combatant = Player(side).Current;
            if (combatant is null || combatant.Status == CombatStatus.None) continue;

            if (combatant.State.TryGetValue("control_until_rend", out var until) && until <= Rend)
            {
                combatant.Status = CombatStatus.None;
                combatant.State.Remove("control_until_rend");
                foreach (var buffId in new[] { "wind_barrier_stun", "wind_barrier_lim", "ice_cross", "round_square", "rift" })
                {
                    if (combatant.Buffs.Remove(buffId))
                        Emit(new BuffRemovedEvent(NextSeq(), side, combatant.Id, buffId, Catalog.GetBuff(buffId).Name));
                }
                Emit(new StatusChangedEvent(NextSeq(), side, combatant.Id, combatant.Status));
            }
        }
    }

    /// <summary>正在结算的技能名（供伤害/回复事件标注来源；技能效果执行期间设置）。</summary>
    private string? _activeSkillName;

    public string? ActiveSkillName => _activeSkillName;

    /// <summary>结晶之力激活检查（设定：上场 5 回合 或 累计造成 20 点魔法伤害）。</summary>
    private void CrystalChecks()
    {
        foreach (var side in new[] { BattleSide.A, BattleSide.B })
        {
            var c = Player(side).Current;
            if (c is null || !c.Hero.Crystal || c.CrystalActive) continue;
            if (c.HeroTime >= 5 || c.MagicDamageDealt >= 20)
                Emit(new CrystalReadyEvent(NextSeq(), side));
        }
    }

    /// <summary>紫月神杖延时伤害：rend 到期对敌方当前英雄结算。</summary>
    private void ProcessZiyuePendings()
    {
        foreach (var pending in _ziyuePendings.ToList())
        {
            pending.RendsRemaining--;
            if (pending.RendsRemaining > 0) continue;
            _ziyuePendings.Remove(pending);

            var attacker = Player(pending.Side).Current;
            var defender = Opponent(pending.Side).Current;
            if (attacker is null || attacker.IsDead || attacker.Id != pending.AttackerId
                || defender is null || defender.IsDead) continue;

            int d = DamageCalculator.ComputeMagicDamage(this, attacker, defender, 4);
            DamageCalculator.Magic(this, attacker, defender, d, isEquipmentPassive: true, source: "紫月神杖");
        }
    }

    /// <summary>二阶红月神杖被动：每次造成伤害附加 round(目标最大HP*14%) - 魔抗削减 的魔法伤害（balancezy 链）。</summary>
    public void ProcRedMoon(Combatant attacker, Combatant defender)
    {
        int d = DamageCalculator.ComputeMagicDamage(this, attacker, defender, (int)Math.Round(defender.Stats.MaxHp * 0.14));
        DamageCalculator.Magic(this, attacker, defender, d, isEquipmentPassive: true, source: "二阶红月神杖");
    }

    /// <summary>紫月神杖被动：施放后第 1、2 回合结束时各造成 4 点魔法伤害（装备被动链）。</summary>
    public void ScheduleZiyue(Combatant attacker, Combatant defender)
    {
        _ziyuePendings.Add(new ZiyuePending { Side = attacker.Side, AttackerId = attacker.Id, RendsRemaining = 1 });
        _ziyuePendings.Add(new ZiyuePending { Side = attacker.Side, AttackerId = attacker.Id, RendsRemaining = 2 });
    }

    /// <summary>
    /// 掠夺机制：每累计 15 点物理伤害掠夺对方 1 金币（按 Config.PlunderDamageStep；一次伤害跨多档可连续掠夺）。
    /// 只按主动造成物理伤害的一方累计（原版 robd/robh 是两个客户端各自视角，服务器端不能同时触发两次）。
    /// </summary>
    public void AccumulatePlunder(Combatant attacker, Combatant defender, int physicalDamage)
    {
        if (physicalDamage <= 0 || attacker.Side == defender.Side) return;

        var attackerPlayer = Player(attacker.Side);
        var defenderPlayer = Player(defender.Side);
        int step = Math.Max(1, Config.PlunderDamageStep);

        attackerPlayer.PhysicalDamageDealt += physicalDamage;
        defenderPlayer.PhysicalDamageTaken += physicalDamage;

        int stolen = (int)(attackerPlayer.PhysicalDamageDealt / step);
        if (stolen <= 0) return;

        attackerPlayer.PhysicalDamageDealt -= stolen * step;
        defenderPlayer.PhysicalDamageTaken = Math.Max(0, defenderPlayer.PhysicalDamageTaken - stolen * step);
        TransferPlunder(defenderPlayer, attackerPlayer, stolen);
    }

    private void TransferPlunder(BattlePlayer from, BattlePlayer to, int amount)
    {
        if (amount <= 0) return;
        // 原版 gold-- 不校验余额：允许被掠夺方金币变为负数（可透支），保证金币守恒且事件数值与钱包一致
        from.Wallet.ForceSpend(amount);
        to.Wallet.Add(amount);
        Emit(new GoldChangedEvent(NextSeq(), from.Side, from.Wallet.Gold, -amount));
        Emit(new GoldChangedEvent(NextSeq(), to.Side, to.Wallet.Gold, amount));
    }

    // ==================== 死亡与换人（阵亡宣告即时，换人/终局延迟 2 秒） ====================

    /// <summary>扫描双方当前英雄：发现新阵亡则立即宣告（阵亡事件/击杀金币/掉落装备），
    /// 并登记 DeathReviveDelaySeconds 秒后再换人或判定终局，让客户端充分展示阵亡。</summary>
    private void AnnounceAndScheduleDeadHeroes()
    {
        bool announced = false;
        foreach (var side in new[] { BattleSide.A, BattleSide.B })
        {
            var combatant = Player(side).Current;
            if (combatant is null || !combatant.IsDead) continue;
            if (_deathDueAt.ContainsKey(side)) continue;

            AnnounceHeroDeath(side);
            _deathDueAt[side] = _resolveElapsed + Config.DeathReviveDelaySeconds;
            announced = true;
        }
        // 阵亡时装备自动脱下回盒 → 立即刷新有效属性
        if (announced) EmitBothStatsSync();
    }

    private void AnnounceHeroDeath(BattleSide side)
    {
        var player = Player(side);
        var killer = Opponent(side);
        var dead = player.Current!;

        Emit(new HeroDiedEvent(NextSeq(), side, dead.Id, dead.Hero.Name));
        player.Deaths++;
        killer.Kills++;
        killer.Wallet.Add(Config.KillGold);
        Emit(new GoldChangedEvent(NextSeq(), killer.Side, killer.Wallet.Gold, Config.KillGold));

        // 装备脱下回道具盒
        foreach (var slot in new[] { EquipmentSlot.Z, EquipmentSlot.X })
        {
            var worn = dead.Equipment.Remove(slot);
            if (worn is { } itemId)
            {
                player.Box.Add(itemId);
                Emit(new EquipmentChangedEvent(NextSeq(), side, slot.ToString(), null));
                EmitItemObtained(side, itemId, "death_return");
            }
        }
    }

    private void ResolveDueDeaths()
    {
        if (_deathDueAt.Count == 0) return;
        foreach (var side in new[] { BattleSide.A, BattleSide.B })
        {
            if (!_deathDueAt.TryGetValue(side, out var due) || _resolveElapsed < due) continue;
            _deathDueAt.Remove(side);
            if (IsFinished) return;
            ResolveHeroDeath(side);
        }
    }

    private void ResolveHeroDeath(BattleSide side)
    {
        var player = Player(side);
        var killer = Opponent(side);

        // 换人：先取下一名英雄，再推进下标（NextHero 定义为 Roster[RosterIndex + 1]，
        // 顺序颠倒会跳过英雄；此前的实现曾导致第一名阵亡直接换上第三名）
        var next = player.HasNextHero ? player.NextHero : null;
        if (next is null)
        {
            Finish(killer.Side, VictoryReason.Annihilation);
            return;
        }
        player.RosterIndex++;
        player.Current = CreateCombatant(side, next);
        Emit(new HeroSwitchedEvent(NextSeq(), side, next.Name, player.Current.Stats.MaxHp, player.Current.Stats.MaxMp));
        // 立即广播权威数值，确保客户端即使漏掉切换事件也能在当回合收敛到正确显示
        EmitHeroStatsSync(side);
    }

    private Combatant CreateCombatant(BattleSide side, HeroDefinition hero)
    {
        var stats = hero.CreateStats();

        // 商店成长补足：1→+4/+5%，2→+8/+10%，3→+13/+15%，4→+18/+20%
        (int hpBonus, double drBonus) = GrowthLevel switch
        {
            1 => (4, 0.05),
            2 => (8, 0.10),
            3 => (13, 0.15),
            4 => (18, 0.20),
            _ => (0, 0.0),
        };
        stats.AddMaxHp(hpBonus);
        // 补足同时回满当前生命：新英雄满血上场（旧版只加上限不加血，
        // 导致换人后 HP 停留在基础值、客户端一直显示残血）
        stats.AddHp(hpBonus);
        stats.AddPhysicalDamageReduction(drBonus);

        var skills = new Dictionary<SkillSlot, SkillRuntime>();
        foreach (var slot in new[] { SkillSlot.Q, SkillSlot.W, SkillSlot.E, SkillSlot.R })
        {
            var def = Catalog.GetSkill(hero, slot);
            if (def is not null)
                skills[slot] = new SkillRuntime(hero.Id, def);
        }

        var combatant = new Combatant(++_combatantSeq, side, hero, stats, skills, Catalog);
        _combatantsById[combatant.Id] = combatant;
        return combatant;
    }

    // ==================== 回合结束（偃革倒戈） ====================

    private void EndRoundAndContinue()
    {
        if (IsFinished) return;

        foreach (var side in new[] { BattleSide.A, BattleSide.B })
        {
            var player = Player(side);
            var combatant = player.Current;

            // 金币 +1
            player.Wallet.Add(Config.RoundEndGold);
            Emit(new GoldChangedEvent(NextSeq(), side, player.Wallet.Gold, Config.RoundEndGold));

            if (combatant is null || combatant.IsDead) continue;

            // 生命回复：hpp（装备/技能提供）
            double hpp = StatsResolver.HpRegen(this, combatant);
            if (hpp > 0)
            {
                int actual = combatant.Stats.AddHp((int)Math.Round(hpp));
                if (actual > 0)
                    Emit(new HealedEvent(NextSeq(), side, combatant.Id, actual, "生命回复"));
            }

            // 洁净之灵（单数回合施放 Q 后的回合末回复）
            var q = combatant.Hero.Id == 7 ? combatant.GetSkill(SkillSlot.Q) : null;
            if (q is not null && q.GetState("heal_pending") is > 0 and var pendingHeal)
            {
                q.SetState("heal_pending", 0);
                int actual = combatant.Stats.AddHp((int)pendingHeal);
                if (actual > 0)
                    Emit(new HealedEvent(NextSeq(), side, combatant.Id, actual, "洁净之灵"));
            }

            // 低血保底：HP ≤ 30% 最大生命 → + round(最大生命 * 7%)
            if (combatant.Stats.Hp <= combatant.Stats.MaxHp * Config.LowHpThreshold)
            {
                int heal = (int)Math.Round(combatant.Stats.MaxHp * Config.LowHpHealRatio);
                int actual = combatant.Stats.AddHp(heal);
                if (actual > 0)
                    Emit(new HealedEvent(NextSeq(), side, combatant.Id, actual, "低血保底"));
            }

            // 魔法回复（除非被重伤/月光剑/予恋之花封锁）
            if (!combatant.MpRegenBlocked && !player.MpRegenBlocked)
            {
                double mpp = StatsResolver.MpRegen(this, combatant);
                if (mpp > 0)
                {
                    int actual = combatant.Stats.AddMp((int)Math.Round(mpp));
                    if (actual != 0)
                        Emit(new MpChangedEvent(NextSeq(), side, combatant.Id, actual));
                }
            }
            combatant.MpRegenBlocked = false;
            player.MpRegenBlocked = false;

            // 回合结束 Buff 挂点（紫月延时等已由 ProcessZiyuePendings 处理）
            ExecuteBuffs(BuffHook.TurnEnd, new BuffContext { Session = this, Self = combatant });

            // 破军之矛冷却递减
            if (combatant.State.GetValueOrDefault("pojun_cd") > 0)
                combatant.State["pojun_cd"]--;
        }

        // 权威属性同步：每回合结束广播双方当前英雄数值（客户端显示以服务器为准）
        EmitHeroStatsSync(BattleSide.A);
        EmitHeroStatsSync(BattleSide.B);

        Emit(new RoundEndedEvent(NextSeq(), Round, NextRound + 1));

        NextRound++;
        if (NextRound > RoundLimit)
        {
            Finish(VictoryJudge.JudgeByRoundExhaustion(PlayerA, PlayerB), VictoryReason.RoundExhausted);
            return;
        }

        ContinueRounds();
    }

    // ==================== 命令处理 ====================

    /// <summary>处理客户端命令。非法命令抛 <see cref="RuleViolationException"/>。</summary>
    public void Execute(BattleCommand command)
    {
        if (IsFinished)
            throw new RuleViolationException("battle_finished");

        switch (command)
        {
            case SubmitActionCommand submit:
                SubmitAction(submit.Side, submit.Action);
                break;
            case ShopPurchaseCommand purchase:
                ShopPurchase(purchase.Side, purchase.ItemId);
                break;
            case EquipCommand equip:
                Equip(equip.Side, equip.Slot, equip.ItemId);
                break;
            case ReviveChoiceCommand revive:
                HandleReviveChoice(revive.Side, revive.Choice);
                break;
            case CrystalChoiceCommand crystal:
                ChooseCrystal(crystal.Side, crystal.Branch);
                break;
            case PauseCommand pause:
                if (pause.Resume) ResumePause(pause.Side);
                else RequestPause(pause.Side);
                break;
            case SurrenderCommand surrender:
                Surrender(surrender.Side);
                break;
            case SetAutoPlayCommand autoPlay:
                SetAutoPlay(autoPlay.Side, autoPlay.Enabled);
                break;
            default:
                throw new RuleViolationException("unknown_command");
        }

        // 任意合法命令（装备/脱装/商店/结晶之力/复苏等）都可能立刻改变有效属性 → 立即同步双方面板
        EmitBothStatsSync();
    }

    /// <summary>该方是否已在当前行动阶段锁定行动。供服务器侧 AI 驱动使用。</summary>
    public bool HasPendingAction(BattleSide side) => _pendingActions.ContainsKey(side);

    /// <summary>切换托管状态（幂等；状态变化时广播事件，驱动方由服务器/离线宿主按 IsAutoPlay 驱动）。</summary>
    private void SetAutoPlay(BattleSide side, bool enabled)
    {
        if (_autoPlay[side] == enabled) return;
        _autoPlay[side] = enabled;
        Emit(new AutoPlayChangedEvent(NextSeq(), side, enabled));
    }

    private void SubmitAction(BattleSide side, PlayerAction action)
    {
        if (Phase != BattlePhase.Action)
            throw new RuleViolationException("not_action_phase");
        if (_pendingActions.ContainsKey(side))
            throw new RuleViolationException("action_already_locked");
        if (IsPaused)
            throw new RuleViolationException("paused");

        var combatant = Player(side).Current
            ?? throw new RuleViolationException("no_combatant");

        // 战斗不能：只是不能普攻/使用技能（在下方 CanBasicAttack/CanCast 校验拦截），仍允许使用消耗品与放弃行动
        if (combatant.Status.Has(CombatStatus.Incapacitated) || combatant.Status.Has(CombatStatus.Limited))
            throw new RuleViolationException("controlled");

        switch (action)
        {
            case BasicAttackAction:
                if (combatant.Status.Has(CombatStatus.Pacified))
                    throw new RuleViolationException("pacified");
                if (!combatant.Status.CanBasicAttack())
                    throw new RuleViolationException("disarmed");
                break;

            case CastSkillAction cast:
                if (combatant.Status.Has(CombatStatus.Pacified))
                    throw new RuleViolationException("pacified");
                if (!combatant.Status.CanCast())
                    throw new RuleViolationException("silenced");
                var runtime = combatant.GetSkill(cast.Slot)
                    ?? throw new RuleViolationException("skill_not_available");
                int mpCost = runtime.Definition.Mp;
                if (cast.ChainQ)
                {
                    // 星辰陨落追加 Q：需额外 Q 耗蓝
                    var q = combatant.GetSkill(SkillSlot.Q)
                        ?? throw new RuleViolationException("chain_q_not_available");
                    if (runtime.Definition.Effect != "ysn_w")
                        throw new RuleViolationException("chain_q_only_for_ysn_w");
                    mpCost += q.Definition.Mp;
                }
                if (combatant.Stats.Mp < mpCost)
                    throw new RuleViolationException("not_enough_mp");
                var effect = SkillEffects.Get(runtime.Definition.Effect);
                effect.Validate(new SkillCastContext
                {
                    Session = this,
                    Caster = combatant,
                    Target = Opponent(side).Current,
                    Slot = cast.Slot,
                    Runtime = runtime,
                });
                break;

            case UseItemAction use:
                var def = Catalog.GetItem(use.ItemId);
                if (def.Kind != ItemKind.Consumable || use.ItemId < 3 || use.ItemId > 12)
                    throw new RuleViolationException("item_not_usable");
                if (!Player(side).Box.Contains(use.ItemId))
                    throw new RuleViolationException("item_not_found");
                break;
        }

        _pendingActions[side] = action;
        Emit(new ActionLockedEvent(NextSeq(), side));

        // 神谕规则校验（维多利娜Q：对方下一回合必须遵守，违反永久 -1 护甲）
        CheckOracle(side, action);

        // 双方都已锁定 → 行动阶段提前结束
        if (_pendingActions.Count == 2)
        {
            PhaseRemainingSeconds = 0;
            FinalizeActions();
        }
    }

    /// <summary>
    /// 神谕校验。修复原版缺陷：ww==2（必须用技能）判定恒为 false 导致永不惩罚。
    /// 规则：1=必须普攻、2=必须用技能、3=必须放弃；违规永久损失 1 点护甲。
    /// </summary>
    private void CheckOracle(BattleSide side, PlayerAction action)
    {
        var combatant = Player(side).Current;
        if (combatant is null) return;
        double rule = combatant.State.GetValueOrDefault("oracle_rule");
        if (rule <= 0) return;

        // 复苏类道具：行动结算时会解除神谕规则（仅在规则生效期间可解除），提交复苏道具本身不视为违反神谕
        if (action is UseItemAction reviveUse && (reviveUse.ItemId == 5 || reviveUse.ItemId == 6))
            return;

        bool violated = rule switch
        {
            1 => action is not BasicAttackAction,
            2 => action is not CastSkillAction,
            3 => action is not SkipAction,
            _ => false,
        };

        combatant.State.Remove("oracle_rule");
        if (combatant.Buffs.Remove("oracle"))
            Emit(new BuffRemovedEvent(NextSeq(), side, combatant.Id, "oracle", "神谕"));
        EmitSkillInfo(side, "oracle", 0);

        if (violated)
        {
            combatant.Stats.AddDefense(-2); // 违反神谕：永久损失 2 点护甲
            Emit(new DamageDealtEvent(NextSeq(), side, combatant.Id, 0, DamageType.True, "神谕违规", null));
            EmitSkillInfo(side, "oracle_result", 1); // 1=违反
        }
        else
        {
            EmitSkillInfo(side, "oracle_result", 0); // 0=遵守
        }
    }

    // ==================== 商店 ====================

    private void ShopPurchase(BattleSide side, int itemId)
    {
        if (Phase != BattlePhase.Shop)
            throw new RuleViolationException("not_shop_phase");

        var player = Player(side);
        var combatant = player.Current;
        var def = Catalog.GetItem(itemId);
        bool overtime = NextRound >= Config.InitialRoundLimit;

        // 加时赛不再出售回复类道具（含复苏类道具，二者同属回复类）
        if (overtime && new[] { 3, 4, 5, 6, 7, 8, 9 }.Contains(itemId))
            throw new RuleViolationException("overtime_no_recovery");

        switch (itemId)
        {
            case 1: // 回合延时：+5 回合，双方同步，每玩家限购 1
                if (player.RoundExtendPurchased)
                    throw new RuleViolationException("round_extend_purchased");
                player.Wallet.Spend(def.Gold);
                player.RoundExtendPurchased = true;
                RoundLimit += Config.RoundExtendAmount;
                // 只发上限变化事件：重复发 BattleStartedEvent 会让客户端误判为新对局重播战歌
                Emit(new RoundLimitChangedEvent(NextSeq(), RoundLimit));
                break;

            case 2: // 回复药：即时 +2 生命，限购 3
                if (player.SmallPotionPurchased >= 3)
                    throw new RuleViolationException("small_potion_limit");
                player.Wallet.Spend(def.Gold);
                player.SmallPotionPurchased++;
                if (combatant is not null && !combatant.IsDead)
                {
                    int actual = combatant.Stats.AddHp(2);
                    if (actual > 0)
                        Emit(new HealedEvent(NextSeq(), side, combatant.Id, actual, "回复药"));
                }
                break;

            default:
                // 装备：红月神杖升级逻辑 + 加时赛吃装备逻辑
                if (def.Kind == ItemKind.Equipment)
                {
                    bool wornOrBoxed = combatant?.Equipment.IsWorn(itemId) == true || player.Box.Contains(itemId);

                    if (itemId == 14 && (wornOrBoxed || player.Box.Contains(27) || combatant?.Equipment.IsWorn(27) == true))
                    {
                        // 红月神杖：已拥有则升级为二阶
                        if (player.Box.Contains(27) || combatant?.Equipment.IsWorn(27) == true)
                            throw new RuleViolationException("hongyue_already_upgraded");
                        player.Wallet.Spend(def.Gold);
                        RemoveOwnedItem(player, combatant, 14);
                        player.Box.Add(27);
                        EmitItemObtained(side, 27, "purchase");
                        break;
                    }

                    if (overtime && wornOrBoxed && !player.HasEatenEquipment)
                    {
                        // 吃装备：永久获得装备属性，全场一次
                        player.Wallet.Spend(def.Gold);
                        player.HasEatenEquipment = true;
                        RemoveOwnedItem(player, combatant, itemId);
                        combatant?.Equipment.Consumed.Add(itemId);
                        break;
                    }

                    player.Wallet.Spend(def.Gold);
                    player.Box.Add(itemId);
                    EmitItemObtained(side, itemId, "purchase");
                    break;
                }

                // 消耗品入盒（容量 30）
                player.Wallet.Spend(def.Gold);
                player.Box.Add(itemId);
                EmitItemObtained(side, itemId, "purchase");
                break;
        }

        Emit(new GoldChangedEvent(NextSeq(), side, player.Wallet.Gold, -def.Gold));
    }

    /// <summary>
    /// 移除玩家拥有的某件装备（穿戴中则脱下并广播事件，在道具盒则取出）。
    /// 用于红月神杖升级（卸下原红月）与加时赛"吃装备"（消耗重复装备）。
    /// </summary>
    private void RemoveOwnedItem(BattlePlayer player, Combatant? combatant, int itemId)
    {
        if (combatant?.Equipment.IsWorn(itemId) == true)
        {
            foreach (var slot in new[] { EquipmentSlot.Z, EquipmentSlot.X })
            {
                if (combatant.Equipment.GetWorn(slot) == itemId)
                {
                    combatant.Equipment.Remove(slot);
                    Emit(new EquipmentChangedEvent(NextSeq(), player.Side, slot.ToString(), null));
                    EmitItemLost(player.Side, itemId, "upgrade_consume");
                }
            }
        }
        else if (player.Box.Contains(itemId))
        {
            player.Box.Remove(itemId);
            EmitItemLost(player.Side, itemId, "upgrade_consume");
        }
    }

    // ==================== 装备 ====================

    private void Equip(BattleSide side, EquipmentSlot slot, int itemId)
    {
        // 原版仅行动阶段可穿戴/脱卸
        if (Phase != BattlePhase.Action)
            throw new RuleViolationException("not_action_phase");

        var player = Player(side);
        var combatant = player.Current
            ?? throw new RuleViolationException("no_combatant");

        if (itemId == 0)
        {
            var removed = combatant.Equipment.Remove(slot);
            if (removed is { } id)
            {
                player.Box.Add(id);
                Emit(new EquipmentChangedEvent(NextSeq(), side, slot.ToString(), null));
                EmitItemObtained(side, id, "unequip");
            }
            return;
        }

        var def = Catalog.GetItem(itemId);
        if (def.Kind != ItemKind.Equipment)
            throw new RuleViolationException("item_not_equipment");
        if (!player.Box.Contains(itemId))
            throw new RuleViolationException("item_not_found");

        player.Box.Remove(itemId);
        EmitItemLost(side, itemId, "equip");
        var replaced = combatant.Equipment.Wear(slot, itemId);
        Emit(new EquipmentChangedEvent(NextSeq(), side, slot.ToString(), itemId));
        if (replaced is { } old)
        {
            player.Box.Add(old);
            EmitItemObtained(side, old, "unequip");
        }
    }

    private void EmitItemObtained(BattleSide side, int itemId, string source)
    {
        var def = Catalog.GetItem(itemId);
        Emit(new ItemObtainedEvent(NextSeq(), side, itemId, def.Name, source));
    }

    private void EmitItemLost(BattleSide side, int itemId, string reason)
    {
        var def = Catalog.GetItem(itemId);
        Emit(new ItemLostEvent(NextSeq(), side, itemId, def.Name, reason));
    }

    /// <summary>广播一侧当前英雄的权威数值（含有效战斗属性）。</summary>
    private void EmitHeroStatsSync(BattleSide side)
    {
        var combatant = Player(side).Current;
        if (combatant is null) return;
        Emit(new HeroStatsSyncEvent(
            NextSeq(), side, combatant.Id, combatant.Hero.Name, combatant.Hero.Id,
            combatant.Stats.Hp, combatant.Stats.MaxHp, combatant.Stats.Mp, combatant.Stats.MaxMp,
            Rules.StatsResolver.Attack(this, combatant),
            Rules.StatsResolver.Defense(this, combatant),
            Rules.StatsResolver.MagicDefense(this, combatant),
            Rules.StatsResolver.ActionPower(this, combatant)));
    }

    /// <summary>立即向双方广播权威有效属性：装备/结晶/技能与状态变化后即时刷新客户端面板。</summary>
    private void EmitBothStatsSync()
    {
        if (IsFinished) return;
        EmitHeroStatsSync(BattleSide.A);
        EmitHeroStatsSync(BattleSide.B);
    }

    /// <summary>广播技能状态信息（洁净点/魔王怒概率/神谕规则等，供客户端 tooltip 展示）。</summary>
    public void EmitSkillInfo(BattleSide side, string key, int value) =>
        Emit(new SkillInfoEvent(NextSeq(), side, key, value));

    /// <summary>每回合开始广播双方当前 Buff 的剩余持续回合（服务器权威，客户端不自行计算）。</summary>
    private void EmitBuffSync()
    {
        foreach (var side in new[] { BattleSide.A, BattleSide.B })
        {
            var combatant = Player(side).Current;
            if (combatant is null) continue;

            var rounds = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var buff in combatant.Buffs.All.OrderBy(b => b.Definition.Id, StringComparer.Ordinal))
                rounds[buff.Definition.Id] = BuffDisplayRounds(combatant, buff);

            Emit(new BuffSyncEvent(NextSeq(), side, combatant.Id, rounds));
        }
    }

    /// <summary>
    /// 计算某 Buff 的展示剩余回合。有回合概念的直接用 RemainingRounds；
    /// 控制类（风之结界/天圆地方/冰雪十字/裂缝）与控制时长达标的时光沙漏/神谕
    /// 由各自状态机给出剩余值；永久/层数型返回 -1（由其他机制展示）。
    /// </summary>
    private int BuffDisplayRounds(Combatant combatant, BuffInstance buff)
    {
        if (buff.RemainingRounds >= 0)
            return buff.RemainingRounds;

        return buff.Definition.Id switch
        {
            "wind_barrier_stun" or "wind_barrier_lim" or "ice_cross" or "round_square" or "rift" =>
                combatant.State.TryGetValue("control_until_rend", out var until)
                    ? Math.Max(1, (int)until - Rend)
                    : 1,
            "hourglass" =>
                combatant.State.TryGetValue("hourglass_rounds", out var hr)
                    ? Math.Max(1, (int)hr)
                    : 1,
            "oracle" => 1,
            _ => -1,
        };
    }

    // ==================== 复苏 ====================

    private void HandleReviveChoice(BattleSide side, ReviveChoice choice)
    {
        if (Phase != BattlePhase.Prepare)
            throw new RuleViolationException("not_prepare_phase");

        var player = Player(side);
        var combatant = player.Current;
        if (combatant is null || !HasRevivableAffliction(combatant))
            throw new RuleViolationException("not_limited");

        switch (choice)
        {
            case ReviveChoice.Cancel:
                return; // 保留不良状态，行动阶段按原状态处理（控制自动跳过）

            case ReviveChoice.UseRevive:
                UseReviveItem(side, 5);
                break;

            case ReviveChoice.UseRevivePlus:
                UseReviveItem(side, 6);
                break;
        }
    }

    /// <summary>
    /// 当前英雄是否存在复苏类道具可解除的不良效果（控制/施法限制/灼烧/被偷护甲/减甲/神谕等）。
    /// 供准备阶段询问与 AI 复苏判断使用。
    /// </summary>
    public bool HasRevivableAffliction(Combatant combatant)
    {
        if (combatant.Status != CombatStatus.None) return true;
        if (combatant.State.GetValueOrDefault("burn_stacks") > 0) return true;
        if (combatant.Buffs.Has("exploitation") || combatant.Buffs.Has("star_rush_stolen")) return true;
        if (combatant.Buffs.Has("oracle") || combatant.State.GetValueOrDefault("oracle_rule") > 0) return true;
        if (_starRushPendings.Any(p => p.VictimSide == combatant.Side && p.VictimId == combatant.Id)) return true;
        if (_windBarrierPendings.Any(p => p.VictimSide == combatant.Side)) return true;
        return false;
    }

    /// <summary>使用复苏胶囊（id 5）/高级复苏胶囊（id 6）：解除全部可解除不良效果 + 下一回合免控（高级额外 +5 生命）。</summary>
    private void UseReviveItem(BattleSide side, int itemId)
    {
        var player = Player(side);
        var combatant = player.Current!;
        if (!player.Box.Contains(itemId))
            throw new RuleViolationException("item_not_found");

        player.Box.Remove(itemId);
        EmitItemLost(side, itemId, "use");
        Emit(new ItemUsedEvent(NextSeq(), side, itemId, Catalog.GetItem(itemId).Name));

        if (itemId == 6)
        {
            int actual = combatant.Stats.AddHp(5);
            if (actual > 0)
                Emit(new HealedEvent(NextSeq(), side, combatant.Id, actual, "高级复苏胶囊"));
        }

        ClearNegativeEffects(combatant);
        ApplyRevival(combatant);
    }

    /// <summary>复苏类道具脏效果清除：解除控制状态与全部可解除不良（旧接口名保留，等价于 ClearNegativeEffects）。</summary>
    public void ClearControlStatus(Combatant combatant) => ClearNegativeEffects(combatant);

    /// <summary>
    /// 解除全部可清除不良效果：
    /// 冰雪十字控制、天圆地方控制、裂缝控制、风之结界控制（含待生效的行动受限）、予恋之花施法限制、
    /// 强力剥削减甲、烈日之箭灼烧、新星冲刺被偷护甲（归还并取消待生效偷取）、仍生效中的神谕规则。
    /// 已违反神谕永久损失的护甲不返还；已阵亡/换下的原施法者不扣新英雄。
    /// </summary>
    public void ClearNegativeEffects(Combatant combatant)
    {
        var side = combatant.Side;

        // 1. 控制类 Buff 与状态位（先移除 Buff 触发 Removed 钩子维护状态位，再整体清空状态）
        foreach (var buffId in new[]
                 {
                     "wind_barrier_stun", "wind_barrier_lim", "ice_cross", "round_square", "rift",
                     "love_flower_enemy",
                 })
        {
            RemoveBuff(combatant, buffId);
        }
        combatant.Status = CombatStatus.None;
        combatant.State.Remove("control_until_rend");
        combatant.State.Remove("limited_until_rend");
        Emit(new StatusChangedEvent(NextSeq(), side, combatant.Id, combatant.Status));

        // 风之结界待生效的追加行动受限：取消，避免清除后下回合仍被挂上
        foreach (var pending in _windBarrierPendings.Where(p => p.VictimSide == side).ToList())
        {
            _windBarrierPendings.Remove(pending);
            var barrierCaster = Opponent(side).Current;
            barrierCaster?.GetSkill(SkillSlot.W)?.SetState("pending", 0);
        }

        // 2. 烈日之箭灼烧
        combatant.State.Remove("burn_stacks");
        combatant.State.Remove("burn_caster");
        RemoveBuff(combatant, "burn");

        // 3. 强力剥削减甲
        RemoveBuff(combatant, "exploitation");

        // 4. 新星冲刺被偷护甲：归还（施法者若仍在场扣回），并取消尚未生效的偷取
        ReleaseStarRushForVictim(combatant);

        // 5. 神谕规则：仅解除仍在生效的规则；已违规扣除的护甲是永久损失，不返还
        double oracleRule = combatant.State.GetValueOrDefault("oracle_rule");
        bool hadOracle = RemoveBuff(combatant, "oracle");
        combatant.State.Remove("oracle_rule");
        if (hadOracle || oracleRule > 0)
            EmitSkillInfo(side, "oracle", 0);
    }

    /// <summary>归还被新星冲刺窃取的护甲并取消相关待生效偷取（复苏解除）。</summary>
    private void ReleaseStarRushForVictim(Combatant victim)
    {
        foreach (var pending in _starRushPendings
                     .Where(p => p.VictimSide == victim.Side && p.VictimId == victim.Id)
                     .ToList())
        {
            _starRushPendings.Remove(pending);
            if (pending.Stolen <= 0) continue;

            var caster = Player(pending.CasterSide).Current;
            bool casterSame = caster is not null && caster.Id == pending.CasterId && !caster.IsDead;
            if (casterSame)
            {
                caster!.Stats.AddDefense(-pending.Stolen);
                RemoveBuff(caster, "star_rush_steal");
            }
            victim.Stats.AddDefense(pending.Stolen);
            RemoveBuff(victim, "star_rush_stolen");
        }
    }

    /// <summary>
    /// 施加复苏免控保护（下一回合内）：准备阶段使用覆盖即将开始的整个回合（1）；
    /// 行动/结算阶段使用覆盖当前余下 + 下一回合（2）。仅抵挡完全行动不能/行动受限/战斗不能。
    /// </summary>
    public void ApplyRevival(Combatant combatant)
    {
        int rounds = Phase == BattlePhase.Prepare ? 1 : 2;
        ApplyBuff(combatant, Catalog.GetBuff("revival"), 1, rounds, BuffApplyMode.Refresh);
    }

    /// <summary>
    /// 尝试对目标施加强控制（完全行动不能/行动受限/战斗不能/施法不能）。
    /// 复苏（下一回合免控）只抵挡完全行动不能/行动受限/战斗不能；夜宴之声（消耗 1 次）抵挡任意控制。
    /// 被抵挡时不打断时光沙漏（不破碎）；真正施加完全行动不能/行动受限/战斗不能会打断时光沙漏（0.8 倍释放）。
    /// 返回是否真正施加（被抵挡时返回 false，调用方据此决定是否挂控制类展示 Buff）。
    /// </summary>
    public bool TryApplyControl(Combatant victim, CombatStatus control, string sourceName)
    {
        bool revivalGuarded = control.Has(CombatStatus.Incapacitated)
                           || control.Has(CombatStatus.Limited)
                           || control.Has(CombatStatus.Pacified);
        if (revivalGuarded && victim.Buffs.Has("revival"))
        {
            int rounds = victim.Buffs.Get("revival")?.RemainingRounds ?? 0;
            Emit(new ControlBlockedEvent(NextSeq(), victim.Side, sourceName, control, "复苏", rounds));
            return false;
        }

        // 夜宴之声：抵挡一次，次数耗尽自动失效
        if (victim.Equipment.IsWorn(26) && Player(victim.Side).NightBanquetUses < 3)
        {
            var victimPlayer = Player(victim.Side);
            victimPlayer.NightBanquetUses++;
            int remaining = Math.Max(0, 3 - victimPlayer.NightBanquetUses);
            Emit(new ControlBlockedEvent(NextSeq(), victim.Side, sourceName, control, "夜宴之声", remaining));
            if (victimPlayer.NightBanquetUses >= 3)
                RemoveNightBanquet(victim);
            return false;
        }

        victim.Status |= control;
        victim.State["control_until_rend"] = Rend + 2;
        Emit(new StatusChangedEvent(NextSeq(), victim.Side, victim.Id, victim.Status));

        // 完全行动不能/行动受限/战斗不能 → 打断时光沙漏
        bool interrupts = control.Has(CombatStatus.Incapacitated)
                       || control.Has(CombatStatus.Limited)
                       || control.Has(CombatStatus.Pacified);
        if (interrupts && victim.Buffs.Get("hourglass") is { } hourglass)
            ReleaseHourglass(victim.Side, victim, hourglass, 0.8);

        return true;
    }

    private void RemoveNightBanquet(Combatant combatant)
    {
        foreach (var slot in new[] { EquipmentSlot.Z, EquipmentSlot.X })
        {
            if (combatant.Equipment.GetWorn(slot) == 26)
            {
                combatant.Equipment.Remove(slot);
                Emit(new EquipmentChangedEvent(NextSeq(), combatant.Side, slot.ToString(), null));
                EmitItemLost(combatant.Side, 26, "banquet_exhausted");
                return;
            }
        }
        if (Player(combatant.Side).Box.Contains(26))
        {
            Player(combatant.Side).Box.Remove(26);
            EmitItemLost(combatant.Side, 26, "banquet_exhausted");
        }
    }

    // ==================== 结晶之力 ====================

    private void ChooseCrystal(BattleSide side, int branch)
    {
        if (branch is < 1 or > 3)
            throw new RuleViolationException("invalid_branch");

        var combatant = Player(side).Current
            ?? throw new RuleViolationException("no_combatant");
        if (!combatant.Hero.Crystal)
            throw new RuleViolationException("no_crystal_power");
        if (combatant.CrystalActive)
            throw new RuleViolationException("crystal_already_chosen");

        combatant.CrystalActive = true;
        combatant.CrystalBranch = branch;
        ApplyCrystalEffects(combatant, branch);
        // 携带英雄信息，供双方公屏/日志显示「某英雄激活了结晶之力某分支（及效果）」
        Emit(new CrystalChosenEvent(NextSeq(), side, branch, combatant.Hero.Id, combatant.Hero.Name));
    }

    /// <summary>结晶之力分支的永久效果（docs/01-combat-system.md §4.5）。</summary>
    private void ApplyCrystalEffects(Combatant caster, int branch)
    {
        switch (caster.Hero.Id)
        {
            case 1: // 奕阳
                if (branch == 1)
                    caster.Stats.AddMagicPenetration(0.3); // 分支1：魔穿 +30% 永久
                break;

            case 6: // 郈与却
                if (branch == 1)
                {
                    var r = caster.GetSkill(Data.SkillSlot.R);
                    if (r is not null) r.Definition = r.Definition with { Mp = r.Definition.Mp + 2 };
                }
                else if (branch == 2)
                {
                    var e = caster.GetSkill(Data.SkillSlot.E);
                    if (e is not null) e.Definition = e.Definition with { Mp = e.Definition.Mp + 2 };
                }
                break;

            case 9: // 郑心予
                if (branch == 3)
                {
                    foreach (var slot in new[] { Data.SkillSlot.Q, Data.SkillSlot.W, Data.SkillSlot.E, Data.SkillSlot.R })
                    {
                        var skill = caster.GetSkill(slot);
                        if (skill is not null)
                            skill.Definition = skill.Definition with { Mp = Math.Max(0, skill.Definition.Mp - 2) };
                    }
                }
                break;

            case 11: // 苏璟静
                if (branch == 2)
                    caster.Stats.AddAttack(4); // 分支2：基础攻击 +4 永久
                break;
        }
    }

    // ==================== 暂停 / 投降 / 掉线 ====================

    private void RequestPause(BattleSide side)
    {
        if (Phase != BattlePhase.Action)
            throw new RuleViolationException("pause_only_in_action");
        if (IsPaused)
            throw new RuleViolationException("already_paused");
        var player = Player(side);
        if (player.PausesLeft <= 0)
            throw new RuleViolationException("no_pause_left");

        player.PausesLeft--;
        player.PausedByMe = true;
        IsPaused = true;
        PauseOwner = side;
        PauseRemainingSeconds = Config.PauseSeconds;
        Emit(new PauseStateChangedEvent(NextSeq(), side, true, Config.PauseSeconds));
    }

    private void ResumePause(BattleSide side)
    {
        if (!IsPaused) return;
        // 仅发起者可主动解除（超时自动解除）
        if (PauseOwner != side) return;

        IsPaused = false;
        PauseOwner = null;
        Emit(new PauseStateChangedEvent(NextSeq(), side, false, 0));
    }

    private void Surrender(BattleSide side)
    {
        if (Round < Config.SurrenderMinRound)
            throw new RuleViolationException("surrender_too_early");
        Emit(new SurrenderEvent(NextSeq(), side));
        Finish(side.Opponent(), VictoryReason.Surrender);
    }

    /// <summary>
    /// 玩家掉线：不再直接判负，改为开启托管让 AI 代打，比赛继续进行；
    /// 玩家重新连接后调用 <see cref="Reconnect"/> 交还操作权（直到比赛结束都可重连）。
    /// </summary>
    public void Disconnect(BattleSide side)
    {
        if (IsFinished) return;
        if (!_disconnected.Add(side)) return;
        Emit(new DisconnectedEvent(NextSeq(), side));
        if (!_autoPlay[side])
        {
            _autoPlay[side] = true;
            _autoDisconnected.Add(side);
            Emit(new AutoPlayChangedEvent(NextSeq(), side, true));
        }
    }

    /// <summary>
    /// 玩家重新连接：若当前托管是掉线自动开启的，则取消托管并把操作权交还玩家。
    /// 若托管是玩家自行开启的则保持不变。
    /// </summary>
    public void Reconnect(BattleSide side)
    {
        if (IsFinished) return;
        if (!_disconnected.Remove(side)) return;
        if (_autoDisconnected.Remove(side) && _autoPlay[side])
        {
            _autoPlay[side] = false;
            Emit(new AutoPlayChangedEvent(NextSeq(), side, false));
        }
    }

    // ==================== 终局 ====================

    private void Finish(BattleSide? winner, VictoryReason reason)
    {
        if (IsFinished) return;
        Winner = winner;
        WinReason = reason;
        Phase = BattlePhase.Ended;
        _ziyuePendings.Clear();
        _windBarrierPendings.Clear();
        _deathDueAt.Clear();
        _resolveOrder.Clear();
        _resolveCursor = 0;
        Emit(new BattleEndedEvent(NextSeq(), winner, reason));
    }
}
