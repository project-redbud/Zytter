using Godot;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Zytter.Core.Ai;
using Zytter.Core.Battle;
using Zytter.Core.Common;
using Zytter.Core.Data;
using Zytter.Core.Drafting;

namespace Zytter.Client;

/// <summary>
/// 离线单人练习宿主：在客户端进程内直接运行权威 <see cref="DraftSession"/> 与
/// <see cref="BattleSession"/>，并用与服务器相同的 <see cref="AiDriver"/> 驱动 B 方（电脑），
/// 通过三个 <see cref="OfflineHub"/> 模拟 SignalR 的调用/事件推送，供禁选与战斗界面无缝复用。
/// 不发起任何网络请求，也不写入服务器战绩/ELO。
/// </summary>
public partial class OfflineHost : Node
{
    private const double TickSeconds = 0.25; // 与服务器 DraftLoopHost / BattleLoopHost 同节拍

    private readonly GameDataCatalog _catalog = GameDataCatalog.LoadDefault();
    private readonly AiDriver _ai = new();

    private DraftSession? _draft;
    private BattleSession? _battle;
    private Guid _roomId;
    private double _draftAccum;
    private double _battleAccum;
    private bool _draftJoined;
    private bool _battleJoined;
    private int _battleSentIndex; // 已推送给客户端的事件数（按 Session.Log 顺序）

    public OfflineHub LobbyHub { get; }
    public OfflineHub BattleHub { get; }
    public OfflineHub ChatHub { get; }

    public OfflineHost()
    {
        LobbyHub = new OfflineHub(this, "lobby");
        BattleHub = new OfflineHub(this, "battle");
        ChatHub = new OfflineHub(this, "chat");
    }

    public override void _Ready() => SetProcess(false);

    // ==================== 生命周期 ====================

    /// <summary>清空上一场离线会话与界面事件订阅（退出离线/开始新练习时调用）。</summary>
    public void Reset()
    {
        LobbyHub.ClearHandlers();
        BattleHub.ClearHandlers();
        ChatHub.ClearHandlers();
        _draft = null;
        _battle = null;
        _roomId = Guid.Empty;
        _draftAccum = 0;
        _battleAccum = 0;
        _draftJoined = false;
        _battleJoined = false;
        _battleSentIndex = 0;
        SetProcess(false);
    }

    /// <summary>开始一局离线单人练习：新建禁选会话（玩家恒为 A 方先手，AI 为 B 方）。</summary>
    public MatchFoundDto StartPractice()
    {
        Reset();
        _roomId = Guid.NewGuid();
        _draft = new DraftSession(_roomId, _catalog.Heroes.Keys.ToList());
        _draft.Start();
        SetProcess(true);
        return new MatchFoundDto(_roomId, BattleSide.A.ToString(), "电脑", 0, Array.Empty<int>());
    }

    /// <summary>禁选完成：沿用同一房间号创建本地权威对局（与服务器 DraftLoopHost → BattleRegistry 对应）。</summary>
    private void CreateBattleIfNeeded()
    {
        if (_battle is not null || _draft is not { IsCompleted: true, Result: { } result })
            return;

        _battle = new BattleSession(
            _catalog, new BattleConfig(), new SystemRng(),
            result.RosterA.Select(_catalog.GetHero).ToList(),
            result.RosterB.Select(_catalog.GetHero).ToList());
        _battleSentIndex = 0;
        _battleJoined = false;
        _battleAccum = 0;
        _battle.Start();
    }

    // ==================== 固定节拍驱动 ====================

    public override void _Process(double delta)
    {
        // 禁选阶段：推进倒计时 + AI 决策 + 广播事件
        if (_draftJoined && _draft is { IsCompleted: false })
        {
            _draftAccum += delta;
            while (_draftAccum >= TickSeconds && _draft is { IsCompleted: false })
            {
                _draftAccum -= TickSeconds;
                _draft.Tick(TickSeconds);
                if (!_draft.IsCompleted)
                    _ai.TickDraft(_draft, BattleSide.B.ToString());
                FlushDraftEvents();
                if (_draft.IsCompleted)
                {
                    CreateBattleIfNeeded();
                    break;
                }
            }
        }

        // 战斗阶段：推进引擎时钟 + AI 决策 + 广播事件
        if (_battleJoined && _battle is { IsFinished: false })
        {
            _battleAccum += delta;
            while (_battleAccum >= TickSeconds && _battle is { IsFinished: false })
            {
                _battleAccum -= TickSeconds;
                _battle.Tick(TickSeconds);
                if (!_battle.IsFinished)
                {
                    // 电脑（B）始终由 AI 驱动；玩家开托管时 A 也由同一驱动实例按 (房间,方) 独立状态驱动
                    _ai.TickBattle(_battle, BattleSide.B, _roomId);
                    if (_battle.IsAutoPlay(BattleSide.A))
                        _ai.TickBattle(_battle, BattleSide.A, _roomId);
                }
                FlushBattleEvents();
            }
        }
    }

    private void FlushDraftEvents()
    {
        if (_draft is null) return;
        var events = _draft.DrainEvents();
        if (events.Count > 0)
            LobbyHub.Emit("DraftEvents", events.ToArray());
    }

    private void FlushBattleEvents()
    {
        if (_battle is null) return;
        var log = _battle.Log;
        if (log.Count <= _battleSentIndex) return;
        var batch = new BattleEvent[log.Count - _battleSentIndex];
        for (int i = 0; i < batch.Length; i++)
            batch[i] = log[_battleSentIndex + i];
        _battleSentIndex = log.Count;
        BattleHub.Emit("Events", batch);
    }

    // ==================== Hub 调用分发 ====================

    internal async Task<object?> InvokeAsync(string kind, string method, object?[] args, Type returnType)
    {
        await Task.CompletedTask;
        try
        {
            return kind switch
            {
                "lobby" => InvokeLobby(method, args),
                "battle" => InvokeBattle(method, args),
                "chat" => InvokeChat(method, args),
                _ => throw new HubException("未知连接类型"),
            };
        }
        catch (RuleViolationException ex)
        {
            throw new HubException(RuleViolationText.Describe(ex));
        }
    }

    private object? InvokeLobby(string method, object?[] args)
    {
        switch (method)
        {
            case "DraftJoin":
            {
                var draft = _draft ?? throw new HubException("禁选不存在或已结束");
                var snapshot = new DraftSnapshotDto(
                    _roomId, BattleSide.A.ToString(), draft.Phase.ToString(), draft.StepIndex,
                    draft.StepRemainingSeconds, draft.HeroPool.ToArray(),
                    draft.BansA.ToArray(), draft.BansB.ToArray(),
                    draft.PicksA.ToArray(), draft.PicksB.ToArray());
                // 补发尚未消费的历史事件（如 DraftStartedEvent），客户端注册监听后按原版流程回放
                FlushDraftEvents();
                _draftJoined = true;
                SetProcess(true);
                return snapshot;
            }
            case "DraftBan":
            {
                var draft = _draft ?? throw new HubException("禁选不存在或已结束");
                draft.Ban(BattleSide.A.ToString(), Convert.ToInt32(args.Length > 2 ? args[2] : 0));
                FlushDraftEvents();
                return null;
            }
            case "DraftPick":
            {
                var draft = _draft ?? throw new HubException("禁选不存在或已结束");
                draft.Pick(BattleSide.A.ToString(), Convert.ToInt32(args.Length > 2 ? args[2] : 0));
                FlushDraftEvents();
                return null;
            }
            case "DraftOrder":
            {
                var draft = _draft ?? throw new HubException("禁选不存在或已结束");
                var order = args.Length > 2 && args[2] is int[] typed ? typed : Array.Empty<int>();
                draft.SubmitOrder(BattleSide.A.ToString(), order.ToArray());
                FlushDraftEvents();
                CreateBattleIfNeeded();
                return null;
            }
            default:
                throw new HubException("离线模式不支持该操作");
        }
    }

    private object? InvokeBattle(string method, object?[] args)
    {
        if (method == "JoinBattle")
        {
            var battle = _battle ?? throw new HubException("对局不存在或已结束");
            var snapshot = BuildBattleSnapshot(battle);
            // 与服务器一致：先补发完整事件日志，再返回快照（客户端按 Seq ≤ LastSeq 仅回放日志）
            FlushBattleEvents();
            _battleJoined = true;
            SetProcess(true);
            return snapshot;
        }

        var session = _battle ?? throw new HubException("你不在任何对局中");
        switch (method)
        {
            case "SubmitAction":
            {
                var dto = args.Length > 1 && args[1] is ActionDto typed
                    ? typed
                    : throw new HubException("缺少行动数据");
                session.Execute(new SubmitActionCommand(BattleSide.A, ToPlayerAction(dto)));
                break;
            }
            case "BuyItem":
                session.Execute(new ShopPurchaseCommand(BattleSide.A, Convert.ToInt32(args[1])));
                break;
            case "Equip":
            {
                var slot = (args[1] as string) switch
                {
                    "Z" => EquipmentSlot.Z,
                    "X" => EquipmentSlot.X,
                    _ => throw new HubException("无效的装备槽"),
                };
                session.Execute(new EquipCommand(BattleSide.A, slot, Convert.ToInt32(args[2])));
                break;
            }
            case "ChooseCrystal":
                session.Execute(new CrystalChoiceCommand(BattleSide.A, Convert.ToInt32(args[1])));
                break;
            case "ReviveChoice":
            {
                int choice = Convert.ToInt32(args[1]);
                var revive = choice == 0 ? ReviveChoice.UseRevive
                    : choice == 1 ? ReviveChoice.UseRevivePlus
                    : ReviveChoice.Cancel;
                session.Execute(new ReviveChoiceCommand(BattleSide.A, revive));
                break;
            }
            case "Pause":
                session.Execute(new PauseCommand(BattleSide.A, Convert.ToBoolean(args[1])));
                break;
            case "Surrender":
                try
                {
                    session.Execute(new SurrenderCommand(BattleSide.A));
                }
                catch (RuleViolationException ex) when (ex.Reason == "surrender_too_early")
                {
                    throw new HubException($"第 {session.Config.SurrenderMinRound} 回合起才可投降");
                }
                break;
            case "SetAutoPlay":
                session.Execute(new SetAutoPlayCommand(BattleSide.A, Convert.ToBoolean(args[1])));
                break;
            default:
                throw new HubException("离线模式不支持该操作");
        }
        FlushBattleEvents();
        return null;
    }

    private static object? InvokeChat(string method, object?[] args)
    {
        // 离线单人练习没有聊天对象：JoinChat/SendChat 静默接受
        return null;
    }

    private BattleSnapshotDto BuildBattleSnapshot(BattleSession session)
    {
        var my = session.Player(BattleSide.A).Current;
        var enemy = session.Player(BattleSide.B).Current;
        return new BattleSnapshotDto(
            _roomId, BattleSide.A.ToString(), session.Round, session.RoundLimit,
            session.Phase.ToString(), session.PhaseRemainingSeconds,
            session.PlayerA.Roster.Select(h => h.Name).ToArray(),
            session.PlayerB.Roster.Select(h => h.Name).ToArray(),
            session.PlayerA.Roster.Select(h => h.Id).ToArray(),
            session.PlayerB.Roster.Select(h => h.Id).ToArray(),
            my?.Hero.Name ?? "", my?.Hero.Id ?? 0, my?.Stats.Hp ?? 0, my?.Stats.MaxHp ?? 0, my?.Stats.Mp ?? 0, my?.Stats.MaxMp ?? 0,
            enemy?.Hero.Name ?? "", enemy?.Hero.Id ?? 0, enemy?.Stats.Hp ?? 0, enemy?.Stats.MaxHp ?? 0, enemy?.Stats.Mp ?? 0, enemy?.Stats.MaxMp ?? 0,
            session.Log.Count > 0 ? session.Log[^1].Seq : 0,
            session.IsAutoPlay(BattleSide.A),
            BuildDraftLog());
    }

    /// <summary>按禁选顺序还原 BP 记录（4 禁 A/B 交替 → 6 选 A/B 交替），供对局日志从 BP 开始记录。</summary>
    private DraftLogEntry[] BuildDraftLog()
    {
        if (_draft is null) return Array.Empty<DraftLogEntry>();
        var log = new List<DraftLogEntry>();
        int banCount = Math.Max(_draft.BansA.Count, _draft.BansB.Count);
        for (int i = 0; i < banCount; i++)
        {
            if (i < _draft.BansA.Count) log.Add(new DraftLogEntry("ban", "A", _draft.BansA[i]));
            if (i < _draft.BansB.Count) log.Add(new DraftLogEntry("ban", "B", _draft.BansB[i]));
        }
        int pickCount = Math.Max(_draft.PicksA.Count, _draft.PicksB.Count);
        for (int i = 0; i < pickCount; i++)
        {
            if (i < _draft.PicksA.Count) log.Add(new DraftLogEntry("pick", "A", _draft.PicksA[i]));
            if (i < _draft.PicksB.Count) log.Add(new DraftLogEntry("pick", "B", _draft.PicksB[i]));
        }
        return log.ToArray();
    }

    private static PlayerAction ToPlayerAction(ActionDto dto) => dto.Kind switch
    {
        "skill" => new CastSkillAction(dto.Slot switch
        {
            "Q" => SkillSlot.Q,
            "W" => SkillSlot.W,
            "E" => SkillSlot.E,
            "R" => SkillSlot.R,
            _ => throw new HubException("无效的技能槽"),
        }, dto.ChainQ),
        "attack" => new BasicAttackAction(),
        "item" => new UseItemAction(dto.ItemId ?? throw new HubException("缺少物品 ID")),
        "skip" => new SkipAction(),
        _ => throw new HubException($"未知行动类型 {dto.Kind}"),
    };
}

/// <summary>进程内 Hub 替身：记录事件处理器并转发调用到 <see cref="OfflineHost"/>。</summary>
public sealed class OfflineHub : IGameHub
{
    private readonly OfflineHost _host;
    private readonly string _kind;
    private readonly Dictionary<string, List<Func<object, Task>>> _handlers = new();

    public OfflineHub(OfflineHost host, string kind)
    {
        _host = host;
        _kind = kind;
    }

    public HubConnectionState State => HubConnectionState.Connected;

    /// <summary>离线连接不会意外断开，永不触发。</summary>
    public event Func<Exception?, Task>? Closed
    {
        add { }
        remove { }
    }

    public IDisposable On<T>(string methodName, Func<T, Task> handler)
    {
        Func<object, Task> wrapper = payload => handler((T)payload);
        if (!_handlers.TryGetValue(methodName, out var list))
        {
            list = new List<Func<object, Task>>();
            _handlers[methodName] = list;
        }
        list.Add(wrapper);
        return new Registration(() => list.Remove(wrapper));
    }

    public Task StartAsync() => Task.CompletedTask;

    public Task DisposeAsync() => Task.CompletedTask;

    public Task InvokeAsync(string method, params object?[] args) =>
        _host.InvokeAsync(_kind, method, args, typeof(void));

    public async Task<T> InvokeAsync<T>(string method, params object?[] args)
    {
        object? result = await _host.InvokeAsync(_kind, method, args, typeof(T));
        return (T)result!;
    }

    public Task<object?> InvokeCoreAsync(string method, Type returnType, object?[] args, CancellationToken cancellationToken) =>
        _host.InvokeAsync(_kind, method, args, returnType);

    internal void Emit(string method, object payload)
    {
        if (!_handlers.TryGetValue(method, out var list)) return;
        foreach (var handler in list.ToArray())
        {
            try
            {
                var task = handler(payload);
                if (task is not null && task.IsFaulted)
                    GD.PrintErr($"[offline] {method} 处理器异常：{task.Exception}");
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[offline] {method} 处理器异常：{ex.Message}");
            }
        }
    }

    internal void ClearHandlers() => _handlers.Clear();

    private sealed class Registration(Action dispose) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            dispose();
        }
    }
}
