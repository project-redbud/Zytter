using Godot;
using Microsoft.AspNetCore.SignalR.Client;
using Zytter.Core.Battle;
using Zytter.Core.Buffs;
using Zytter.Core.Data;
using Zytter.Core.Heroes;

namespace Zytter.Client;

/// <summary>
/// 战斗界面：消费服务器权威事件流驱动表现层，客户端不计算任何规则。
/// 交互采用原版流程：先选择行动（技能/普攻/道具）→ 查看说明 → 点【确定】提交。
/// </summary>
public partial class Battle : Control
{
    private Label _roundLabel = null!;
    private Label _phaseLabel = null!;
    private Label _selection = null!;
    private RichTextLabel _log = null!;
    private TextureRect _selfPortrait = null!;
    private TextureRect _enemyPortrait = null!;
    private Label _selfName = null!;
    private Label _enemyName = null!;
    private ProgressBar _selfHp = null!;
    private ProgressBar _selfMp = null!;
    private ProgressBar _enemyHp = null!;
    private ProgressBar _enemyMp = null!;
    private Label _selfHpText = null!;
    private Label _selfMpText = null!;
    private Label _enemyHpText = null!;
    private Label _enemyMpText = null!;
    private Label _selfMeta = null!;
    private Label _enemyStatus = null!;
    private Button _q = null!;
    private Button _w = null!;
    private Button _e = null!;
    private Button _r = null!;
    private Button _attack = null!;
    private Button _confirm = null!;
    private Button _skip = null!;
    private Button _surrender = null!;
    private Button _autoPlayBtn = null!;
    private bool _autoPlay;

    /// <summary>规则常量（与服务器 BattleConfig 默认值一致）：投降最早可用的回合数。</summary>
    private static readonly BattleConfig SurrenderRule = new();
    private Button _itemBoxBtn = null!;
    private PanelContainer _shopPanel = null!;
    private PanelContainer _itemBoxPanel = null!;
    private PanelContainer _crystalPanel = null!;
    private PanelContainer _chainQPanel = null!;
    private GridContainer _shopItems = null!;
    private TextureRect _shopPreviewIcon = null!;
    private Label _shopPreviewName = null!;
    private Label _shopPreviewMeta = null!;
    private Label _shopPreviewDesc = null!;
    private Button _shopConfirmBuy = null!;
    private int _selectedShopItemId;
    private bool _shopBuying;
    private VBoxContainer _items = null!;
    private Label _shopTitle = null!;
    private LineEdit _chatInput = null!;
    private Button _chatSend = null!;
    private Button _branch1 = null!;
    private Button _branch2 = null!;
    private Button _branch3 = null!;

    // ==================== 状态跟踪 ====================

    private sealed class Unit
    {
        public string Name = "";
        public int HeroId;
        public int Hp;
        public int MaxHp;
        public int Mp;
        public int MaxMp;
        public int Gold;
        public double Attack;
        public double Defense;
        public double MagicDefense;
        public double ActionPower;
        public readonly Dictionary<string, int> Buffs = new(); // buffId → 层数
        public readonly Dictionary<string, int> BuffDurations = new(); // buffId → 剩余回合（-1=永久）
        public CombatStatus Status = CombatStatus.None;
        public bool CrystalActive;
        public int CrystalBranch;
    }

    private readonly Dictionary<string, Unit> _units = new() { ["A"] = new Unit(), ["B"] = new Unit() };
    private readonly Dictionary<int, int> _box = new();          // 道具盒 itemId → 数量
    private readonly Dictionary<string, int?> _equipment = new() { ["Z"] = null, ["X"] = null };
    private readonly Dictionary<string, Dictionary<string, int?>> _equipmentBySide = new()
    {
        ["A"] = new() { ["Z"] = null, ["X"] = null },
        ["B"] = new() { ["Z"] = null, ["X"] = null },
    };
    private readonly System.Collections.Concurrent.ConcurrentQueue<BattleEvent> _pendingEvents = new();
    private readonly GameDataCatalog _catalog = GameDataCatalog.LoadDefault();

    private string _mySide = "A";
    private bool _inActionPhase;
    private bool _inShopPhase;
    private BattlePhase _currentPhase = BattlePhase.Warmup;
    private double _phaseRemaining;
    private bool _actionLocked;
    private int _roundNumber;
    private ActionDto? _pendingAction;      // 选中的行动（确定后提交）

    /// <summary>加入对局时的快照序号：重放的历史事件（Seq ≤ 该值）只记日志、不重复应用状态。</summary>
    private long _snapshotSeq;

    /// <summary>已应用到本地状态的最大事件序号（重连时用于跳过已处理的旧事件、应用断线期间错过的事件）。</summary>
    private long _lastAppliedSeq;

    /// <summary>已写入日志的最大事件序号（重连时跳过服务器重放的历史日志，避免重复）。</summary>
    private long _logFloorSeq;

    /// <summary>首次加入对局的重放阶段：只记日志不应用状态（快照会给出当前状态）。</summary>
    private bool _suppressLiveApply;

    // 掉线重连浮层（掉线后不返回主界面，横幅提示 + 5 秒倒计时自动重试 + 立即重试按钮）
    private Control _reconnectOverlay = null!;
    private Label _reconnectCountdown = null!;
    private Button _reconnectRetry = null!;
    private bool _reconnecting;
    private bool _reconnectInFlight;
    private double _reconnectRemaining;

    // 双方后备英雄追踪（战绩栏 + 原版 BGM 切换）
    private readonly Dictionary<string, int> _rosterSizes = new();
    private readonly Dictionary<string, int> _deaths = new() { ["A"] = 0, ["B"] = 0 };
    private readonly Dictionary<string, string[]> _rosterNames = new();

    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _chatQueue = new();
    private Label _scoreBoard = null!;
    private PanelContainer _resultPanel = null!;
    private Button _resultExport = null!;
    private Label _resultExportHint = null!;
    private BattleFx _fx = null!;

    /// <summary>本次对局全量日志（纯文本，供结算界面「导出日志」写入 txt）。</summary>
    private readonly List<string> _logLines = new();
    private string _exportLogText = "";

    // 技能状态信息（purity/kill_chance/oracle），用于动态 tooltip 与神谕提示
    private readonly Dictionary<string, Dictionary<string, int>> _skillInfo = new()
    {
        ["A"] = new(),
        ["B"] = new(),
    };

    // 幸运数字全屏横幅
    private Label _luckBanner = null!;
    private double _luckBannerRemaining;

    // 二次确认（放弃/投降）
    private PanelContainer _confirmPanel = null!;
    private PanelContainer _revivePanel = null!;
    private string _pendingConfirm = "";

    // 换人后强制补满（drain 批次末尾）
    private string? _switchedSideThisDrain;

    // Buff 图标行（原版式）
    private HBoxContainer _selfBuffs = null!;
    private HBoxContainer _enemyBuffs = null!;
    private int _buffVersion;
    private bool _buffIconsBuilt;

    // ===== 装备图标栏 / 属性面板数值滚动 =====
    private sealed class PanelRoll
    {
        public double Hp, MaxHp, Mp, MaxMp, Atk, Def, Adf, Move, Gold;
        public double THp, TMaxHp, TMp, TMaxMp, TAtk, TDef, TAdf, TMove, TGold;
    }

    private HBoxContainer _selfEquip = null!;
    private HBoxContainer _enemyEquip = null!;
    private bool _equipIconsBuilt;
    private string _equipSig = "";
    private bool _enemyEquipBuilt;
    private string _enemyEquipSig = "";
    private bool _rollInit;
    private readonly PanelRoll _selfRoll = new();
    private readonly PanelRoll _enemyRoll = new();

    public override void _Ready()
    {
        _roundLabel = GetNode<Label>("%RoundLabel");
        _phaseLabel = GetNode<Label>("%PhaseLabel");
        _selection = GetNode<Label>("%Selection");
        _log = GetNode<RichTextLabel>("%Log");
        _selfPortrait = GetNode<TextureRect>("%SelfPortrait");
        _enemyPortrait = GetNode<TextureRect>("%EnemyPortrait");
        _selfName = GetNode<Label>("%SelfName");
        _enemyName = GetNode<Label>("%EnemyName");
        _selfHp = GetNode<ProgressBar>("%SelfHp");
        _selfMp = GetNode<ProgressBar>("%SelfMp");
        _enemyHp = GetNode<ProgressBar>("%EnemyHp");
        _enemyMp = GetNode<ProgressBar>("%EnemyMp");
        _selfHpText = GetNode<Label>("%SelfHpText");
        _selfMpText = GetNode<Label>("%SelfMpText");
        _enemyHpText = GetNode<Label>("%EnemyHpText");
        _enemyMpText = GetNode<Label>("%EnemyMpText");
        _selfMeta = GetNode<Label>("%SelfMeta");
        _enemyStatus = GetNode<Label>("%EnemyStatus");
        _selfBuffs = GetNode<HBoxContainer>("%SelfBuffs");
        _enemyBuffs = GetNode<HBoxContainer>("%EnemyBuffs");
        _selfEquip = GetNode<HBoxContainer>("%SelfEquip");
        _enemyEquip = GetNode<HBoxContainer>("%EnemyEquip");
        _q = GetNode<Button>("%Q");
        _w = GetNode<Button>("%W");
        _e = GetNode<Button>("%E");
        _r = GetNode<Button>("%R");
        _attack = GetNode<Button>("%Attack");
        _confirm = GetNode<Button>("%Confirm");
        _skip = GetNode<Button>("%Skip");
        _surrender = GetNode<Button>("%Surrender");
        _autoPlayBtn = GetNode<Button>("%AutoPlay");
        _itemBoxBtn = GetNode<Button>("%ItemBoxBtn");
        _shopPanel = GetNode<PanelContainer>("%ShopPanel");
        _itemBoxPanel = GetNode<PanelContainer>("%ItemBoxPanel");
        _crystalPanel = GetNode<PanelContainer>("%CrystalPanel");
        _chainQPanel = GetNode<PanelContainer>("%ChainQPanel");
        _shopItems = GetNode<GridContainer>("%ShopItems");
        _shopPreviewIcon = GetNode<TextureRect>("%ShopPreviewIcon");
        _shopPreviewName = GetNode<Label>("%ShopPreviewName");
        _shopPreviewMeta = GetNode<Label>("%ShopPreviewMeta");
        _shopPreviewDesc = GetNode<Label>("%ShopPreviewDesc");
        _shopConfirmBuy = GetNode<Button>("%ShopConfirmBuy");
        _shopConfirmBuy.Pressed += () => _ = ConfirmBuyAsync();
        _items = GetNode<VBoxContainer>("%Items");
        _shopTitle = GetNode<Label>("%ShopTitle");
        _chatInput = GetNode<LineEdit>("%ChatInput");
        _chatSend = GetNode<Button>("%ChatSend");
        _branch1 = GetNode<Button>("%Branch1");
        _branch2 = GetNode<Button>("%Branch2");
        _branch3 = GetNode<Button>("%Branch3");
        _scoreBoard = GetNode<Label>("%ScoreBoard");
        _resultPanel = GetNode<PanelContainer>("%ResultPanel");
        _resultExport = GetNode<Button>("%ResultExport");
        _resultExportHint = GetNode<Label>("%ResultExportHint");
        _resultExportHint.Visible = false;
        _resultExport.Pressed += OnExportLogPressed;
        _luckBanner = GetNode<Label>("%LuckBanner");
        _confirmPanel = GetNode<PanelContainer>("%ConfirmPanel");
        _revivePanel = GetNode<PanelContainer>("%RevivePanel");
        GetNode<Button>("%ReviveUse").Pressed += () => SendReviveChoice(0);
        GetNode<Button>("%RevivePlus").Pressed += () => SendReviveChoice(1);
        GetNode<Button>("%ReviveCancel").Pressed += () => SendReviveChoice(2);
        _reconnectOverlay = GetNode<Control>("%ReconnectOverlay");
        _reconnectCountdown = GetNode<Label>("%ReconnectCountdown");
        _reconnectRetry = GetNode<Button>("%ReconnectRetry");
        _reconnectRetry.Pressed += () =>
        {
            if (_reconnectInFlight) return;
            _reconnectRemaining = 0;
            _ = AttemptReconnectAsync();
        };
        GetNode<Button>("%ResultBack").Pressed += OnBackPressed;

        // 二次确认（放弃/投降）
        GetNode<Button>("%ConfirmYes").Pressed += OnConfirmYes;
        GetNode<Button>("%ConfirmNo").Pressed += () => { _confirmPanel.Visible = false; _pendingConfirm = ""; };

        SettingsButton.Attach(this, 34, 10, 10); // 仅右上角叠加，不改动原界面 Root 布局（顶栏已留 34px 占位）

        // 受击/命中动效与浮动伤害数字层（最上层，不拦截鼠标）
        _fx = new BattleFx { Name = "BattleFx" };
        AddChild(_fx);
        _fx.AnchorLeft = 0f;
        _fx.AnchorTop = 0f;
        _fx.AnchorRight = 1f;
        _fx.AnchorBottom = 1f;
        _fx.OffsetLeft = 0f;
        _fx.OffsetTop = 0f;
        _fx.OffsetRight = 0f;
        _fx.OffsetBottom = 0f;
        _fx.Bind(GetNode<Control>("Root"), _selfPortrait, _enemyPortrait);

        _log.BbcodeEnabled = true;

        _attack.TooltipText = "普通攻击：造成 攻击力 − 对方护甲×(1−物穿) 的物理伤害（可被闪避）";
        _attack.Pressed += OnAttackPressed;
        _q.Pressed += () => OnSkillPressed(SkillSlot.Q);
        _w.Pressed += () => OnSkillPressed(SkillSlot.W);
        _e.Pressed += () => OnSkillPressed(SkillSlot.E);
        _r.Pressed += () => OnSkillPressed(SkillSlot.R);
        _confirm.Pressed += OnConfirmPressed;
        _skip.Pressed += OnSkipPressed;
        _surrender.Pressed += OnSurrenderPressed;
        _surrender.Disabled = true; // 第 SurrenderMinRound 回合起才可投降
        _autoPlayBtn.Toggled += OnAutoPlayToggled;
        _itemBoxBtn.Pressed += OnItemBoxToggle;
        _chatSend.Pressed += () => _ = SendChatAsync();
        _chatInput.TextSubmitted += text => { _ = SendChatAsync(); };
        _branch1.Pressed += () => _ = SendCommand("ChooseCrystal", 1);
        _branch2.Pressed += () => _ = SendCommand("ChooseCrystal", 2);
        _branch3.Pressed += () => _ = SendCommand("ChooseCrystal", 3);

        // 杨圣诺 W（星辰陨落）追加 Q 确认（原版弹窗）
        GetNode<Button>("%ChainQYes").Pressed += () =>
        {
            _chainQPanel.Visible = false;
            var skill = _catalog.GetSkill(_catalog.GetHero(3), SkillSlot.W)!;
            var q = _catalog.GetSkill(_catalog.GetHero(3), SkillSlot.Q)!;
            _pendingAction = new ActionDto("skill", "W", ChainQ: true);
            _selection.Text = $"已选择【W】{skill.Name} 并追加【Q】{q.Name}（共耗蓝 {skill.Mp + q.Mp}）— 点【确定】提交";
        };
        GetNode<Button>("%ChainQNo").Pressed += () =>
        {
            _chainQPanel.Visible = false;
            var skill = _catalog.GetSkill(_catalog.GetHero(3), SkillSlot.W)!;
            _pendingAction = new ActionDto("skill", "W");
            _selection.Text = $"已选择【W】{skill.Name}（耗蓝 {skill.Mp}）— 点【确定】提交";
        };

        // 商店不可提前关闭（无关闭按钮）；道具盒可随时关闭
        GetNode<Button>("%ItemBoxClose").Pressed += () => _itemBoxPanel.Visible = false;

        SetActionsEnabled(false);
        _ = JoinBattleAsync();
    }

    public override void _Process(double delta)
    {
        // 掉线重连倒计时（每 5 秒滚动一次自动重试，也可点击【立即重试】）
        if (_reconnecting && !_reconnectInFlight)
        {
            _reconnectRemaining -= delta;
            if (_reconnectRemaining <= 0)
            {
                _reconnectRemaining = 0;
                _reconnectCountdown.Text = "正在重试连接……";
                _ = AttemptReconnectAsync();
            }
            else
            {
                _reconnectCountdown.Text = $"{Math.Ceiling(_reconnectRemaining):0} 秒后自动重试……";
            }
        }

        // 属性面板数值滚动（装备/成长造成的数值变化平滑过渡）
        UpdateRollingDisplay(delta);

        // 各阶段倒计时统一刷新（运筹帷幄/商店/励兵秣马/兵戎相见/热身）
        if (_phaseRemaining > 0 && _currentPhase != BattlePhase.Ended)
        {
            _phaseRemaining -= delta;
            string name = _currentPhase switch
            {
                BattlePhase.Warmup => "热身",
                BattlePhase.Shop => "商店购物",
                BattlePhase.Prepare => "励兵秣马",
                BattlePhase.Action => "运筹帷幄",
                BattlePhase.Resolving => "兵戎相见",
                _ => "",
            };
            _phaseLabel.Text = $"{name}（{Math.Max(0, Math.Ceiling(_phaseRemaining)):0} 秒）";
            if (_inShopPhase)
                _shopTitle.Text = $"学园商店（金币 {_units[_mySide].Gold}，剩余 {Math.Max(0, Math.Ceiling(_phaseRemaining)):0} 秒）";
        }

        // 幸运数字横幅淡出
        if (_luckBannerRemaining > 0)
        {
            _luckBannerRemaining -= delta;
            if (_luckBannerRemaining <= 0)
                _luckBanner.Visible = false;
        }
    }

    private void DrainChat()
    {
        while (_chatQueue.TryDequeue(out var text))
            AppendLog($"[聊天] {text}");
    }

    private void OnSkipPressed()
    {
        if (!_inActionPhase || _actionLocked || _autoPlay) return;
        GetNode<Label>("%ConfirmLabel").Text = "确定本回合放弃行动吗？";
        _pendingConfirm = "skip";
        _confirmPanel.Visible = true;
    }

    private void OnSurrenderPressed()
    {
        if (_roundNumber < SurrenderRule.SurrenderMinRound)
        {
            AppendLog($"第 {SurrenderRule.SurrenderMinRound} 回合起才可投降。", "gold");
            return;
        }
        GetNode<Label>("%ConfirmLabel").Text = $"确定要投降认负吗？（第 {SurrenderRule.SurrenderMinRound} 回合起可投降）";
        _pendingConfirm = "surrender";
        _confirmPanel.Visible = true;
    }

    private async void OnConfirmYes()
    {
        _confirmPanel.Visible = false;
        var action = _pendingConfirm;
        _pendingConfirm = "";
        if (action == "skip")
            await SubmitAction(new ActionDto("skip"));
        else if (action == "surrender")
            await SendCommand("Surrender");
    }

    /// <summary>幸运数字全屏横幅（奕阳 Q/W/E、魔王怒、风之结界等判定）。</summary>
    private void ShowLuckBanner(LuckRollEvent roll)
    {
        string who = roll.Side.ToString() == _mySide ? "我方" : "对方";
        string result = roll.Success ? "✔ 成功" : "✘ 失败";
        string rollText = roll.Sides >= 100
            ? $"掷出 {roll.Rolled}（0~99）/ 概率 {roll.Threshold}%"
            : $"掷出 {roll.Rolled} / 阈值 {roll.Threshold}";
        _luckBanner.Text = $"【{who}】{roll.SkillName} 幸运数字判定\n{rollText} → {result}";
        _luckBanner.Visible = true;
        _luckBannerRemaining = 2.5;
    }

    // ==================== 加入对局 ====================

    private async Task JoinBattleAsync()
    {
        var net = Net.Instance;
        try
        {
            await net.EnsureBattleAsync();
            net.Battle!.On<BattleEvent[]>("Events", OnEvents);

            await net.EnsureChatAsync();
            // 聊天消息也走主线程队列（直接写 UI 会因线程问题延迟到下一次推送才显示）
            net.Chat!.On<ChatMessageDto>("ChatMessage", OnChatMessage);
            await net.Chat!.InvokeAsync("JoinChat", net.RoomId, net.Token);

            _suppressLiveApply = true; // 首次加入：服务器重放的历史事件只记日志，状态以快照为准
            var snap = await net.Battle!.InvokeAsync<BattleSnapshotDto>(
                "JoinBattle", new JoinBattleRequest(net.RoomId, net.Token));
            AppendDraftLog(snap.Side, snap.DraftLog); // 日志从 BP 阶段开始：按禁选顺序输出禁用/选用
            DrainEvents(); // 先处理快照前到达的重放事件（日志），再应用快照
            ApplySnapshot(snap, rejoin: false);
            AppendLog($"已加入对局（第 {snap.Round} 回合，上限 {snap.RoundLimit}，你是 {snap.Side} 方）");
        }
        catch (Exception ex)
        {
            AppendLog($"加入对局失败：{ex.Message}", "red");
            if (Net.IsConnectivityError(ex))
            {
                // 服务器关闭/掉线：直接退回登录界面，而不是停在连接失败面板
                Net.Instance.NotifyServerLost("无法连接服务器（服务器可能已关闭），请重新登录。");
                return;
            }
            GetNode<Label>("%ResultTitle").Text = "连接失败";
            GetNode<Label>("%ResultReason").Text = $"（{ex.Message}）";
            GetNode<Label>("%ResultStats").Text = "请检查服务器是否运行，然后返回主菜单重试。";
            _resultPanel.Visible = true;
        }
    }

    private Task OnChatMessage(ChatMessageDto m)
    {
        _chatQueue.Enqueue($"💬 {m.Sender}：{m.Text}");
        CallDeferred(nameof(DrainChat));
        return Task.CompletedTask;
    }

    /// <summary>把禁选记录按 BP 顺序写入对局日志（热身开始时即从禁用/选用开始展示）。</summary>
    private void AppendDraftLog(string mySide, DraftLogEntry[]? entries)
    {
        if (entries is null || entries.Length == 0) return;
        foreach (var entry in entries)
        {
            string who = entry.Side == mySide ? "我方" : "对方";
            bool ban = entry.Kind == "ban";
            if (entry.HeroId == 0 || !_catalog.Heroes.ContainsKey(entry.HeroId))
                AppendLog($"{who}放弃{(ban ? "禁用" : "选用")}（弃权）", "gold");
            else
                AppendLog($"{who}{(ban ? "禁用" : "选用")}了【{_catalog.GetHero(entry.HeroId).Name}】", "gold");
        }
    }

    /// <summary>应用服务器快照：阶段/剩余秒数、双方当前英雄与血量魔法、托管状态等。</summary>
    private void ApplySnapshot(BattleSnapshotDto snap, bool rejoin)
    {
        _mySide = snap.Side;
        _snapshotSeq = Math.Max(_snapshotSeq, snap.LastSeq);
        _lastAppliedSeq = Math.Max(_lastAppliedSeq, snap.LastSeq);
        _logFloorSeq = Math.Max(_logFloorSeq, snap.LastSeq);
        _suppressLiveApply = false;
        _autoPlay = snap.MyAutoPlay;

        // 从权威快照恢复当前阶段与剩余秒数（含热身 20 秒倒计时，否则要等首个 PhaseChanged 才有秒数）
        if (Enum.TryParse<BattlePhase>(snap.Phase, true, out var snapPhase))
        {
            _currentPhase = snapPhase;
            _phaseRemaining = snap.PhaseRemainingSeconds;
            _inActionPhase = snapPhase == BattlePhase.Action;
            _inShopPhase = snapPhase == BattlePhase.Shop;
            _phaseLabel.Text = $"{PhaseName(snapPhase)}（{Math.Max(0, Math.Ceiling(_phaseRemaining)):0} 秒）";
            if (!_inShopPhase) _shopPanel.Visible = false;
        }
        var enemySide = snap.Side == "A" ? "B" : "A";
        _rosterSizes[snap.Side] = snap.Side == "A" ? snap.RosterA.Length : snap.RosterB.Length;
        _rosterSizes[enemySide] = enemySide == "A" ? snap.RosterA.Length : snap.RosterB.Length;
        _rosterNames[snap.Side] = snap.Side == "A" ? snap.TeamA : snap.TeamB;
        _rosterNames[enemySide] = enemySide == "A" ? snap.TeamA : snap.TeamB;
        if (!rejoin)
        {
            _deaths["A"] = 0;
            _deaths["B"] = 0;
        }
        // 重连时 Buff/结晶/装备/金币等状态已由错过的事件重建，不能再清空 Buff
        SetUnit(snap.Side, snap.MyHeroId, snap.MyHeroName, snap.MyHp, snap.MyMaxHp, snap.MyMp, snap.MyMaxMp, resetBuffs: !rejoin);
        SetUnit(enemySide, snap.EnemyHeroId, snap.EnemyHeroName, snap.EnemyHp, snap.EnemyMaxHp, snap.EnemyMp, snap.EnemyMaxMp, resetBuffs: !rejoin);

        ReconfigureSkillButtons();
        UpdateAllLabels();
        UpdateScoreBoard();
        ApplyAutoPlayUi();
    }

    /// <summary>与服务器的连接断开（由 Net 通知）：不返回主界面，留在当前战斗屏并开始自动重连。</summary>
    public void OnHubConnectionLost(string hubName)
    {
        if (_currentPhase == BattlePhase.Ended) return;
        if (_reconnecting) return;
        _reconnecting = true;
        _reconnectInFlight = false;
        _reconnectRemaining = 5;
        _reconnectOverlay.Visible = true;
        _reconnectOverlay.MoveToFront();
        _reconnectCountdown.Text = "5 秒后自动重试……";
        AppendLog("与服务器的连接已断开，正在重试连接（期间由 AI 托管）……", "gold");
    }

    /// <summary>尝试重连：重建三条连接 → 重新注册事件 → JoinBattle（服务器补发历史事件与快照）。</summary>
    private async Task AttemptReconnectAsync()
    {
        if (_reconnectInFlight) return;
        _reconnectInFlight = true;
        _reconnectCountdown.Text = "正在重试连接……";
        try
        {
            var net = Net.Instance;
            await net.ReconnectGameAsync();
            if (!IsInstanceValid(this) || !IsInsideTree()) return;

            net.Battle!.On<BattleEvent[]>("Events", OnEvents);
            net.Chat!.On<ChatMessageDto>("ChatMessage", OnChatMessage);
            try { await net.Chat!.InvokeAsync("JoinChat", net.RoomId, net.Token).WaitAsync(TimeSpan.FromSeconds(5)); }
            catch { /* 聊天连接失败不影响对局重连 */ }

            var snap = await net.Battle!.InvokeAsync<BattleSnapshotDto>(
                    "JoinBattle", new JoinBattleRequest(net.RoomId, net.Token))
                .WaitAsync(TimeSpan.FromSeconds(10));
            if (!IsInstanceValid(this) || !IsInsideTree()) return;

            DrainEvents(); // 处理服务器重放的遗漏事件（只应用未处理过的事件）
            ApplySnapshot(snap, rejoin: true);
            _reconnecting = false;
            _reconnectInFlight = false;
            _reconnectOverlay.Visible = false;
            AppendLog($"已重新连接对局（第 {snap.Round} 回合）", "green");
        }
        catch (Microsoft.AspNetCore.SignalR.HubException ex)
        {
            // 业务拒绝（如对局已结束并被清理）：停止重连，返回主菜单
            GD.PrintErr($"[battle] 重连被拒绝：{ex.Message}");
            _reconnecting = false;
            _reconnectInFlight = false;
            _reconnectOverlay.Visible = false;
            AppendLog($"无法重新连接：{ex.Message}，返回主菜单。", "red");
            if (IsInsideTree())
                GetTree().ChangeSceneToFile("res://scenes/MainMenu.tscn");
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[battle] 重连失败：{ex.Message}");
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            _reconnectInFlight = false;
            _reconnectRemaining = 5;
            _reconnectCountdown.Text = "连接失败，5 秒后自动重试……";
        }
    }

    /// <summary>设置单位数值。resetBuffs=false 用于权威同步事件（只校正数值，不清空 Buff/状态追踪）。</summary>
    private void SetUnit(string side, int heroId, string name, int hp, int maxHp, int mp, int maxMp, bool resetBuffs = true)
    {
        var unit = _units[side];
        unit.HeroId = heroId;
        unit.Name = name;
        unit.Hp = hp;
        unit.MaxHp = maxHp;
        unit.Mp = mp;
        unit.MaxMp = maxMp;
        if (resetBuffs)
        {
            unit.Buffs.Clear();
            unit.BuffDurations.Clear();
            unit.Status = CombatStatus.None;
            unit.CrystalActive = false;
            unit.CrystalBranch = 0;
            _buffVersion++;
            // 初始/换人先用英雄基础属性打底，权威 HeroStatsSyncEvent 到达后再覆盖校正
            if (heroId != 0 && _catalog.Heroes.ContainsKey(heroId))
            {
                var hero = _catalog.GetHero(heroId);
                unit.Attack = hero.Atk;
                unit.Defense = hero.Def;
                unit.MagicDefense = hero.Adf;
                unit.ActionPower = hero.Move;
            }
        }
    }

    // ==================== 技能按钮（当前英雄） ====================

    private void ReconfigureSkillButtons()
    {
        var heroId = _units[_mySide].HeroId;
        if (heroId == 0) return;
        var owner = _units[_mySide];
        int magicBonus = CrystalSkillText.MagicBonus(owner.CrystalBranch, owner.CrystalActive && owner.Buffs.ContainsKey("slaughter_wind"));

        foreach (var (slot, button) in new[]
                 {
                     (SkillSlot.Q, _q), (SkillSlot.W, _w), (SkillSlot.E, _e), (SkillSlot.R, _r),
                 })
        {
            var skill = _catalog.GetSkill(_catalog.GetHero(heroId), slot);
            if (skill is null)
            {
                button.Visible = false;
                continue;
            }
            button.Visible = true;
            button.TooltipText = CrystalSkillText.Tooltip(heroId, owner.CrystalBranch, owner.CrystalActive, slot, skill, magicBonus);
            string iconPath = Net.SkillIcon(heroId, slot);
            if (ResourceLoader.Exists(iconPath))
            {
                // 有图标：只显示图标，不显示文字（说明在悬停提示中）
                button.Icon = GD.Load<Texture2D>(iconPath);
                button.Text = "";
                button.CustomMinimumSize = new Vector2(76, 48);
            }
            else
            {
                button.Icon = null;
                button.Text = $"【{slot}】{skill.Name}";
            }
        }

        // 英雄头像与说明
        _selfName.Text = $"我方：{_units[_mySide].Name}";
        _enemyName.Text = $"对方：{_units[_mySide == "A" ? "B" : "A"].Name}";
        SetPortrait(_selfPortrait, heroId);
        SetPortrait(_enemyPortrait, _units[_mySide == "A" ? "B" : "A"].HeroId);
        _selfPortrait.TooltipText = UiHelpers.HeroTooltip(heroId);
        _enemyPortrait.TooltipText = UiHelpers.HeroTooltip(_units[_mySide == "A" ? "B" : "A"].HeroId);
    }

    private static void SetPortrait(TextureRect rect, int heroId)
    {
        string path = Net.HeroPortrait(heroId);
        if (ResourceLoader.Exists(path))
            rect.Texture = GD.Load<Texture2D>(path);
    }

    // ==================== 事件流 ====================

    private Task OnEvents(BattleEvent[] events)
    {
        foreach (var e in events)
            _pendingEvents.Enqueue(e);
        CallDeferred(nameof(DrainEvents));
        return Task.CompletedTask;
    }

    private void DrainEvents()
    {
        _switchedSideThisDrain = null;
        while (_pendingEvents.TryDequeue(out var e))
        {
            if (e.Seq <= _logFloorSeq) continue; // 重连时服务器重放的已处理事件：不重复记日志/应用状态
            try
            {
                // 重放的历史事件（首次加入或重连时已应用过的）只写日志，不重复应用状态
                bool live = !_suppressLiveApply && e.Seq > _lastAppliedSeq;
                HandleEvent(e, live);
                _logFloorSeq = e.Seq;
                if (live) _lastAppliedSeq = e.Seq;
            }
            catch (Exception ex)
            {
                // 防毒化：单个事件异常不得阻塞后续事件处理（否则会造成客户端与服务器状态漂移）
                GD.PrintErr($"[battle] 事件 {e.GetType().Name} 处理失败（已跳过）：{ex}");
                _logFloorSeq = e.Seq;
            }
        }

        // 强制补满：本批次发生换人后，将新英雄的血蓝强制拉满（用户反馈的换人残血兜底）
        if (_switchedSideThisDrain is { } switchedSide)
        {
            var unit = _units[switchedSide];
            unit.Hp = unit.MaxHp;
            unit.Mp = unit.MaxMp;
        }

        UpdateAllLabels();
    }

    private void HandleEvent(BattleEvent e, bool live)
    {
        switch (e)
        {
            case BattleStartedEvent started:
                AppendLog($"对局开始，回合上限 {started.RoundLimit}。");
                // BGM 切换不依赖 live：加入对局较晚时该事件以重放形式到达，也必须切掉禁选 BGM
                Net.Instance.PlayBattleBgm();
                if (live)
                {
                    Net.Instance.PlaySfx("startmatch");
                }
                break;
            case RoundLimitChangedEvent limit:
                _roundLabel.Text = $"第 {_roundNumber} / {limit.RoundLimit} 回合";
                AppendLog($"回合上限延长至 {limit.RoundLimit}。", "gold");
                break;
            case RoundStartedEvent round:
                _roundNumber = round.Round;
                _surrender.Disabled = round.Round < SurrenderRule.SurrenderMinRound;
                _roundLabel.Text = $"第 {round.Round} / {round.RoundLimit} 回合";
                AppendLog($"━━━ 第 {round.Round} / {round.RoundLimit} 回合 ━━━", "gold");
                break;
            case ShopOpenedEvent shop:
                AppendLog($"🛒 商店开放：+{shop.GoldGranted} 金币，购物时限 {shop.ShoppingSeconds} 秒", "gold");
                if (live && shop.Side.ToString() == _mySide)
                {
                    _phaseRemaining = shop.ShoppingSeconds;
                    _inShopPhase = true;
                    RebuildShopPanel();
                    _shopPanel.Visible = true;
                }
                break;
            case PhaseChangedEvent phase:
                if (live)
                {
                    _currentPhase = phase.Phase;
                    _inActionPhase = phase.Phase == BattlePhase.Action;
                    _inShopPhase = phase.Phase == BattlePhase.Shop;
                    _actionLocked = false;
                    _pendingAction = null;
                    _phaseRemaining = phase.RemainingSeconds;
                    ApplyAutoPlayUi();
                    RefreshRevivePrompt();
                    _selection.Text = _autoPlay && _inActionPhase
                        ? "托管中：AI 正在自动行动（点击【托管中】可取消）"
                        : "点击技能/普攻选择本回合行动，再点【确定】提交";
                    if (phase.Phase != BattlePhase.Shop)
                    {
                        _shopPanel.Visible = false; // 商店阶段结束自动关闭
                    }
                    if (Net.Instance.IsBot && _inActionPhase && !_autoPlay)
                    {
                        _ = Task.Run(async () =>
                        {
                            await Task.Delay(500);
                            CallDeferred(nameof(BotAutoAttack));
                        });
                    }
                }
                AppendLog($"阶段：{PhaseName(phase.Phase)}");
                break;
            case SkillCastEvent cast:
                AppendLog($"{SideName(cast.Side)}释放了【{cast.SkillName}】（消耗魔法 {cast.MpCost}）", "sky");
                if (live)
                {
                    ApplyMpDelta(cast.Side.ToString(), -cast.MpCost);
                    Net.Instance.PlaySfx("magic");
                    if (_catalog.Skills.TryGetValue(cast.SkillId, out var skillDef))
                    {
                        bool casterOnSelf = cast.Side.ToString() == _mySide;
                        int casterHeroId = _units[cast.Side.ToString()].HeroId;
                        _fx.PlaySkillCast(casterOnSelf, skillDef, ResolveSkillIconTexture(casterHeroId, skillDef.Id));
                    }
                }
                break;
            case BasicAttackEvent attack:
            {
                string attackerName = SideName(attack.Side);
                if (attack.DodgeThreshold <= 0)
                {
                    AppendLog($"{attackerName}发起普攻");
                }
                else
                {
                    // 闪避归属防守方：闪现+（阈值 8 / 80%）或闪现（阈值 6 / 60%）
                    string defenderName = attack.Side.ToString() == _mySide ? "对方" : "我方";
                    string dodgeName = attack.DodgeThreshold >= 8 ? "闪现+" : "闪现";
                    if (attack.Dodged)
                        AppendLog($"{attackerName}发起普攻，被{defenderName}的【{dodgeName}】闪避！（掷出 {attack.DodgeRoll}，需小于 {attack.DodgeThreshold}）", "gold");
                    else
                        AppendLog($"{attackerName}发起普攻（{defenderName}的【{dodgeName}】闪避判定：掷出 {attack.DodgeRoll}，需小于 {attack.DodgeThreshold}，未闪避）");
                }
                if (live)
                {
                    Net.Instance.PlaySfx("atk");
                    _fx.PlayBasicAttack(attack.Side.ToString() == _mySide, !attack.Dodged);
                    if (attack.Dodged)
                        _fx.PlayDodge(attack.Side.ToString() != _mySide); // 被攻击方闪避
                }
                break;
            }
            case DamageDealtEvent damage:
            {
                string typeName = damage.Type switch
                {
                    DamageType.Physical => "物理",
                    DamageType.Magical => "魔法",
                    DamageType.True => "真实",
                    _ => damage.Type.ToString(),
                };
                string from = string.IsNullOrEmpty(damage.Source)
                    ? ""
                    : $"（来源：{(damage.SourceSide is { } srcSide ? SideName(srcSide) + "·" : "")}{damage.Source}）";
                string overflow = damage.Overflow > 0 ? $"（溢出 {damage.Overflow} 点）" : "";
                int shownDamage = damage.Amount + damage.Overflow;
                AppendLog($"{SideName(damage.TargetSide)}受到 {shownDamage} 点{typeName}伤害{overflow}{from}", "red");
                if (live)
                {
                    ApplyHpDelta(damage.TargetSide.ToString(), -damage.Amount);
                    // 浮动伤害数字与受击特效：红=物理 / 蓝=魔法 / 白=真实（溢出时显示完整伤害值）
                    _fx.PlayDamage(damage.TargetSide.ToString() == _mySide, shownDamage, damage.Type);
                }
                break;
            }
            case HealedEvent heal:
            {
                string from = string.IsNullOrEmpty(heal.Source) ? "" : $"（来源：{heal.Source}）";
                AppendLog($"{SideName(heal.Side)}回复 {heal.Amount} 点生命{from}", "green");
                if (live)
                {
                    ApplyHpDelta(heal.Side.ToString(), heal.Amount);
                    _fx.PlayHeal(heal.Side.ToString() == _mySide, heal.Amount);
                }
                break;
            }
            case MpChangedEvent mp:
                if (live)
                {
                    ApplyMpDelta(mp.Side.ToString(), mp.Delta);
                    if (mp.Delta > 0)
                        _fx.PlayMana(mp.Side.ToString() == _mySide, mp.Delta);
                }
                if (!string.IsNullOrEmpty(mp.Source))
                    AppendLog($"{SideName(mp.Side)}魔法 {(mp.Delta >= 0 ? "+" : "")}{mp.Delta}（来源：{mp.Source}）", "sky");
                break;
            case GoldChangedEvent gold:
                if (live)
                {
                    _units[gold.Side.ToString()].Gold = gold.Gold;
                    if (gold.Delta != 0 && gold.Side.ToString() != _mySide)
                        AppendLog($"💰 {SideName(gold.Side)}金币 {gold.Gold}（{gold.Delta:+0;-0}）", "gold");
                    // 商店打开时立即刷新标题与可购买状态（修复买完后剩余金币不刷新）
                    if (_shopPanel.Visible && gold.Side.ToString() == _mySide)
                        RebuildShopPanel();
                }
                break;
            case ItemObtainedEvent obtained:
                if (live && obtained.Side.ToString() == _mySide)
                {
                    _box[obtained.ItemId] = _box.GetValueOrDefault(obtained.ItemId) + 1;
                    if (_itemBoxPanel.Visible) RebuildItemBoxPanel();
                }
                if (obtained.Source == "purchase")
                    AppendLog($"{SideName(obtained.Side)}购买了【{obtained.ItemName}】", "sky");
                break;
            case ItemLostEvent lost:
                if (live && lost.Side.ToString() == _mySide)
                {
                    _box[lost.ItemId] = _box.GetValueOrDefault(lost.ItemId) - 1;
                    if (_box[lost.ItemId] <= 0) _box.Remove(lost.ItemId);
                    if (_itemBoxPanel.Visible) RebuildItemBoxPanel();
                }
                break;
            case ItemUsedEvent item:
                AppendLog($"{SideName(item.Side)}使用了【{item.ItemName}】");
                if (live)
                {
                    var usedItem = _catalog.GetItem(item.ItemId);
                    _fx.PlayItemUse(item.Side.ToString() == _mySide, usedItem, ItemFlyOrigin());
                }
                break;
            case EquipmentChangedEvent equip:
                if (equip.ItemId is { } equippedLogId)
                    AppendLog($"{SideName(equip.Side)} {equip.Slot} 槽装备了【{_catalog.GetItem(equippedLogId).Name}】", "sky");
                else
                    AppendLog($"{SideName(equip.Side)} 卸下了 {equip.Slot} 槽装备", "sky");
                if (live)
                {
                    _equipmentBySide[equip.Side.ToString()][equip.Slot] = equip.ItemId;
                    if (equip.Side.ToString() == _mySide)
                        _equipment[equip.Slot] = equip.ItemId;
                    if (equip.ItemId is { } equippedId)
                    {
                        bool onSelf = equip.Side.ToString() == _mySide;
                        var equippedDef = _catalog.GetItem(equippedId);
                        _fx.PlayEquip(onSelf, equippedId, ItemFlyOrigin());
                        _fx.PlayStatChanges(onSelf, equippedDef);
                    }
                    if (_itemBoxPanel.Visible) RebuildItemBoxPanel();
                }
                break;
            case HeroStatsSyncEvent sync:
                // 权威同步：以服务器数值为准校正本地显示（界限突破/商店成长/换人等上限变化）
                if (live)
                {
                    SetUnit(sync.Side.ToString(), sync.HeroId, sync.HeroName, sync.Hp, sync.MaxHp, sync.Mp, sync.MaxMp, resetBuffs: false);
                    var unit = _units[sync.Side.ToString()];
                    unit.Attack = sync.Attack;
                    unit.Defense = sync.Defense;
                    unit.MagicDefense = sync.MagicDefense;
                    unit.ActionPower = sync.ActionPower;
                    UpdateAttackTooltip();
                }
                break;
            case LuckRollEvent roll:
                if (live)
                    ShowLuckBanner(roll);
                string rollText = roll.Sides >= 100
                    ? $"掷出 {roll.Rolled}（概率 {roll.Threshold}%）"
                    : $"掷出 {roll.Rolled}（阈值 {roll.Threshold}）";
                AppendLog($"{SideName(roll.Side)}的【{roll.SkillName}】{rollText}→ {(roll.Success ? "成功" : "失败")}", roll.Success ? "green" : "red");
                break;
            case SkillInfoEvent info:
                _skillInfo[info.Side.ToString()][info.Key] = info.Value;
                if (live)
                {
                    switch (info.Key)
                    {
                        case "purity":
                            if (info.Side.ToString() == _mySide)
                                AppendLog($"洁净点：{info.Value} / 8", "sky");
                            UpdateSkillTooltips();
                            break;
                        case "kill_chance":
                            if (info.Side.ToString() == _mySide)
                                AppendLog($"魔王怒秒杀概率：{info.Value}%", "sky");
                            UpdateSkillTooltips();
                            break;
                        case "oracle":
                            if (info.Value > 0)
                            {
                                string rule = info.Value switch { 1 => "必须普攻", 2 => "必须使用技能", _ => "必须放弃行动" };
                                AppendLog($"🔮 神谕：{SideName(info.Side)}下回合{rule}，违反将永久损失 2 点护甲！", "gold");
                            }
                            break;
                        case "oracle_result":
                            if (info.Value == 1)
                                AppendLog($"⛓ {SideName(info.Side)}违反了神谕，永久损失 2 点护甲！", "red");
                            else
                                AppendLog($"{SideName(info.Side)}遵守了神谕。", "green");
                            break;
                        case "guards":
                            // 公主号令禁卫军数量变化 → 日志显示剩余数量 + 刷新 Buff 图标 tooltip
                            AppendLog($"公主号令：{SideName(info.Side)}剩余禁卫军 {info.Value} 名", "sky");
                            _buffVersion++;
                            break;
                    }
                }
                else if (info.Key is "purity" or "kill_chance" or "guards")
                {
                    UpdateSkillTooltips();
                    _buffVersion++;
                }
                break;
            case HeroDiedEvent died:
                AppendLog($"☠ {SideName(died.Side)}的【{died.HeroName}】阵亡！", "red");
                if (live)
                {
                    _deaths[died.Side.ToString()]++;
                    Net.Instance.PlaySfx("dead");
                    _fx.PlayDeath(died.Side.ToString() == _mySide);
                    UpdateBattleBgm();
                    UpdateScoreBoard();
                    // 阵亡后结晶之力选择已失效：自动关闭分支弹窗，避免点了无法选择也关不掉
                    if (died.Side.ToString() == _mySide)
                        _crystalPanel.Visible = false;
                }
                break;
            case HeroSwitchedEvent switched:
                AppendLog($"{SideName(switched.Side)}换上了【{switched.HeroName}】（HP {switched.MaxHp}/{switched.MaxHp}，MP {switched.MaxMp}/{switched.MaxMp}）", "sky");
                if (live)
                {
                    string switchedSide = switched.Side.ToString();
                    bool switchedSelf = switchedSide == _mySide;
                    var oldPortraitTex = switchedSelf ? _selfPortrait.Texture : _enemyPortrait.Texture;
                    _switchedSideThisDrain = switchedSide;
                    Net.Instance.PlaySfx("kill");
                    UpdateBattleBgm();
                    if (switchedSelf)
                    {
                        var heroId = _catalog.Heroes.Values.First(h => h.Name == switched.HeroName).Id;
                        SetUnit(_mySide, heroId, switched.HeroName, switched.MaxHp, switched.MaxHp, switched.MaxMp, switched.MaxMp);
                        ReconfigureSkillButtons();
                    }
                    else
                    {
                        var enemySide = _mySide == "A" ? "B" : "A";
                        var heroId = _catalog.Heroes.Values.First(h => h.Name == switched.HeroName).Id;
                        SetUnit(enemySide, heroId, switched.HeroName, switched.MaxHp, switched.MaxHp, switched.MaxMp, switched.MaxMp);
                        SetPortrait(_enemyPortrait, heroId);
                    }
                    _fx.PlaySwitch(switchedSelf, oldPortraitTex);
                }
                break;
            case ActionSkippedEvent skipped:
                AppendLog($"{SideName(skipped.Side)}放弃行动（{SkipReasonText(skipped.Reason)}）");
                break;
            case ControlBlockedEvent blocked:
            {
                string who = SideName(blocked.Side);
                string controlName = blocked.Control.DisplayName();
                if (blocked.Blocker == "夜宴之声")
                    AppendLog($"{who}的【夜宴之声】抵挡了【{blocked.SourceName}】的【{controlName}】的控制效果（剩余 {blocked.RemainingUses} 次）", "gold");
                else
                    AppendLog($"{who}的【{blocked.Blocker}】免疫了【{blocked.SourceName}】的【{controlName}】的控制效果"
                              + (blocked.RemainingUses > 0 ? $"（剩余 {blocked.RemainingUses} 回合）" : ""), "gold");
                break;
            }
            case BuffAppliedEvent buff:
            {
                if (live)
                {
                    string buffSide = buff.Side.ToString();
                    var unit = _units[buffSide];
                    // 服务器 BuffAppliedEvent.Stacks 已是累计后的总层数，直接覆盖而非累加
                    unit.Buffs[buff.BuffId] = buff.Stacks;
                    unit.BuffDurations[buff.BuffId] = buff.DurationRounds;
                    _buffVersion++;
                    _fx.PlayStatusPopup(buffSide == _mySide, ResolveBuffIconTexture(buff.BuffId),
                        BuildBuffTooltip(buffSide, buff.BuffId, buff.Stacks, unit));
                }
                AppendLog($"{SideName(buff.Side)}获得【{buff.BuffName}】", "gold");
                break;
            }
            case BuffRemovedEvent buffRemoved:
            {
                if (live)
                {
                    var unit = _units[buffRemoved.Side.ToString()];
                    unit.Buffs.Remove(buffRemoved.BuffId);
                    unit.BuffDurations.Remove(buffRemoved.BuffId);
                    _buffVersion++;
                }
                AppendLog($"{SideName(buffRemoved.Side)}的【{buffRemoved.BuffName}】消失");
                break;
            }
            case BuffSyncEvent sync:
            {
                if (live)
                {
                    var unit = _units[sync.Side.ToString()];
                    foreach (var (buffId, rounds) in sync.Rounds)
                    {
                        // 重连场景补全服务器仍有、但本地缺失的 Buff（层数取 1 兜底）
                        unit.Buffs.TryAdd(buffId, 1);
                        unit.BuffDurations[buffId] = rounds;
                    }
                    _buffVersion++;
                }
                break;
            }
            case StatusChangedEvent status:
                if (live)
                {
                    _units[status.Side.ToString()].Status = status.Status;
                    if (status.Side.ToString() == _mySide)
                        RefreshRevivePrompt();
                }
                break;
            case CrystalReadyEvent crystal:
                if (live && crystal.Side.ToString() == _mySide)
                {
                    AppendLog("★ 结晶之力已激活！请选择分支。", "gold");
                    if (_autoPlay)
                    {
                        AppendLog("托管中：由 AI 自动选择结晶分支。", "gold");
                        _crystalPanel.Visible = false;
                        break;
                    }
                    var texts = CrystalBranchTexts(_units[_mySide].HeroId);
                    var branchButtons = new[] { (_branch1, texts[0]), (_branch2, texts[1]), (_branch3, texts[2]) };
                    foreach (var (button, text) in branchButtons)
                    {
                        button.Text = text;
                        button.TooltipText = $"结晶之力分支：{text}";
                    }
                    _crystalPanel.Visible = true;
                }
                break;
            case CrystalChosenEvent chosen:
            {
                // 公屏/日志：双方都能看到是哪名英雄激活了结晶之力、选了哪个分支及其效果
                string heroName = chosen.HeroId != 0 && _catalog.Heroes.ContainsKey(chosen.HeroId)
                    ? _catalog.GetHero(chosen.HeroId).Name
                    : chosen.HeroName;
                string effectText = "";
                if (chosen.HeroId != 0)
                {
                    var texts = CrystalBranchTexts(chosen.HeroId);
                    if (chosen.Branch >= 1 && chosen.Branch <= texts.Length)
                        effectText = texts[chosen.Branch - 1];
                }
                if (string.IsNullOrEmpty(effectText))
                    effectText = $"分支{chosen.Branch}";
                string who = string.IsNullOrEmpty(heroName)
                    ? SideName(chosen.Side)
                    : $"{SideName(chosen.Side)}【{heroName}】";
                AppendLog($"{who}激活了结晶之力（{effectText}）", "gold");
                if (live)
                {
                    var chosenSide = chosen.Side.ToString();
                    var crystalUnit = _units[chosenSide];
                    crystalUnit.CrystalActive = true;
                    crystalUnit.CrystalBranch = chosen.Branch;
                    if (chosenSide == _mySide)
                    {
                        _crystalPanel.Visible = false; // 选择后立即关闭弹窗
                        ReconfigureSkillButtons();     // 技能文本立即切换为结晶之力版本
                        UpdateSkillTooltips();
                    }
                }
                break;
            }
            case ActionLockedEvent locked:
                if (live && locked.Side.ToString() == _mySide)
                {
                    _actionLocked = true;
                    _pendingAction = null;
                    SetActionsEnabled(false);
                }
                break;
            case AutoPlayChangedEvent auto:
                AppendLog(auto.Enabled ? $"{SideName(auto.Side)}开启了托管" : $"{SideName(auto.Side)}取消了托管", "gold");
                if (live && auto.Side.ToString() == _mySide)
                {
                    _autoPlay = auto.Enabled;
                    ApplyAutoPlayUi();
                }
                break;
            case DisconnectedEvent disconnected:
                AppendLog($"{SideName(disconnected.Side)}掉线，进入托管状态，等待重新连接……", "gold");
                break;
            case PauseStateChangedEvent pause:
                AppendLog(pause.Paused ? $"⏸ {SideName(pause.Side)}发起了暂停" : "▶ 暂停解除");
                break;
            case BattleEndedEvent ended:
                string winner = ended.Winner is null ? "平局" : SideName(ended.Winner.Value);
                AppendLog($"🏁 对局结束！胜者：{winner}（{EndReasonText(ended.Reason)}）", "gold");
                if (live)
                {
                    if (ended.Winner is { } w)
                    {
                        Net.Instance.PlaySfx(w.ToString() == _mySide ? "win" : "lose");
                        Net.Instance.PlayLoopBgm(w.ToString() == _mySide ? "win" : "lose");
                    }
                    SetActionsEnabled(false);
                    _autoPlayBtn.Disabled = true;
                    _crystalPanel.Visible = false;
                    _shopPanel.Visible = false;
                    _revivePanel.Visible = false;
                    OpenSettlement(ended);
                }
                break;
        }
    }

    /// <summary>结晶之力分支效果说明（docs/01-combat-system.md §4.5）。</summary>
    private static string[] CrystalBranchTexts(int heroId) => heroId switch
    {
        1 => new[]
        {
            "分支1：魔法穿透 +30%（永久）",
            "分支2：烈日之箭 100% 命中",
            "分支3：屠杀之风加成 +6",
        },
        6 => new[]
        {
            "分支1：云霄之巅 +2攻击+2行动力（R耗蓝+2）",
            "分支2：星月奇迹 14伤害且无视行动力（E耗蓝+2）",
            "分支3：先入为主改为技能伤害+30%",
        },
        9 => new[]
        {
            "分支1：解除流星单数回合限制",
            "分支2：流星伤害 12→20",
            "分支3：全部技能耗蓝 -2",
        },
        11 => new[]
        {
            "分支1：光炽剑 +3伤害+2回复",
            "分支2：基础攻击 +4（永久）",
            "分支3：闪现+ 持续3回合且可叠加",
        },
        _ => new[] { "分支 1", "分支 2", "分支 3" },
    };

    // ==================== 行动选择与确认（原版两步流程） ====================

    private void OnSkillPressed(SkillSlot slot)
    {
        if (!_inActionPhase || _actionLocked || _autoPlay) return;
        var heroId = _units[_mySide].HeroId;
        var me = _units[_mySide];
        var skill = _catalog.GetSkill(_catalog.GetHero(heroId), slot);
        if (skill is null) return;
        bool isXyhQ = heroId == 7 && slot == SkillSlot.Q;
        int purity = _skillInfo[_mySide].GetValueOrDefault("purity");
        // 谢悠涵 Q【洁净之灵】：耗蓝 = 当前洁净点（动态值，不能用图鉴静态 Mp=0）
        int mpCost = isXyhQ
            ? purity
            : me.CrystalActive ? CrystalSkillText.MpCost(heroId, me.CrystalBranch, slot, skill) : skill.Mp;
        int magicBonus = CrystalSkillText.MagicBonus(me.CrystalBranch, me.CrystalActive && me.Buffs.ContainsKey("slaughter_wind"));
        string skillDesc = me.CrystalActive ? CrystalSkillText.Describe(heroId, me.CrystalBranch, slot, skill, magicBonus) : skill.Describe;

        if (isXyhQ && purity <= 0)
        {
            _selection.Text = "当前洁净点为 0，无法释放【洁净之灵】（受到伤害可累积洁净点，上限 8）";
            return;
        }
        if (me.Mp < mpCost)
        {
            _selection.Text = isXyhQ
                ? $"魔法不足：【洁净之灵】需要 {mpCost} 点魔法（当前 {me.Mp}，洁净点 {purity} / 8）"
                : $"魔法不足：{skill.Name} 需要 {mpCost} 点魔法（当前 {me.Mp}）";
            AppendLog($"魔法不足，无法释放【{skill.Name}】。", "red");
            return;
        }

        // 杨圣诺 W（星辰陨落）：询问是否追加一次 Q（原版弹窗确认）
        if (heroId == 3 && slot == SkillSlot.W)
        {
            var q = _catalog.GetSkill(_catalog.GetHero(heroId), SkillSlot.Q);
            if (q is not null && me.Mp >= mpCost + q.Mp)
            {
                _chainQPanel.Visible = true;
                return;
            }
        }

        _pendingAction = new ActionDto("skill", slot.ToString());
        _selection.Text = isXyhQ
            ? $"已选择【{slot}】{skill.Name}（当前洁净点 {purity} 点，消耗魔法 {mpCost}）：{skillDesc.Replace('\n', ' ')} — 点【确定】提交"
            : $"已选择【{slot}】{skill.Name}（耗蓝 {mpCost}）：{skillDesc.Replace('\n', ' ')} — 点【确定】提交";
    }

    private void OnAttackPressed()
    {
        if (!_inActionPhase || _actionLocked || _autoPlay) return;
        _pendingAction = new ActionDto("attack");
        _selection.Text = "已选择【普攻】— 点【确定】提交";
    }

    private async void OnConfirmPressed()
    {
        if (_pendingAction is null)
        {
            _selection.Text = "请先选择行动";
            return;
        }
        await SubmitAction(_pendingAction);
    }

    private async Task SubmitAction(ActionDto action)
    {
        if (_autoPlay) return; // 托管中由服务器/离线宿主自动提交行动
        if (_actionLocked && action.Kind != "skip") return;
        try
        {
            await Net.Instance.Battle!.InvokeAsync("SubmitAction", Net.Instance.Token, action);
            _actionLocked = true;
            _pendingAction = null;
            _selection.Text = "行动已提交，等待对方……";
            SetActionsEnabled(false);
        }
        catch (Exception ex)
        {
            AppendLog($"行动被拒绝：{ex.Message}", "red");
            _selection.Text = $"行动被拒绝：{ex.Message}";
        }
    }

    private async void BotAutoAttack()
    {
        if (_inActionPhase && !_actionLocked)
            await SubmitAction(new ActionDto("attack"));
    }

    // ==================== 商店 ====================

    /// <summary>重建商店：左侧纯图标网格，点击物品先在右侧预览名称/价格/说明，再点【确定】购买。</summary>
    private void RebuildShopPanel()
    {
        foreach (var child in _shopItems.GetChildren())
            child.QueueFree();

        var gold = _units[_mySide].Gold;
        _shopTitle.Text = $"学园商店（金币 {gold}，剩余 {Math.Max(0, Math.Ceiling(_phaseRemaining)):0} 秒）";

        // 原版顺序：消耗品（1~12）在前，装备（13~27）在后
        foreach (var item in _catalog.Items.Values.OrderBy(i => i.Id))
        {
            bool affordable = gold >= item.Gold;
            string iconPath = Net.ItemIcon(item.Id);
            var button = new Button
            {
                Text = "",
                Disabled = !affordable,
                CustomMinimumSize = new Vector2(76, 76),
                TooltipText = UiHelpers.ItemTooltip(item, _box.GetValueOrDefault(item.Id)),
            };
            if (ResourceLoader.Exists(iconPath))
                button.Icon = GD.Load<Texture2D>(iconPath);
            else
                button.Text = item.Name;
            int itemId = item.Id;
            button.Pressed += () => ShowShopItem(itemId);
            _shopItems.AddChild(button);
        }

        ResetShopPreview();
        if (_autoPlay) _shopConfirmBuy.Disabled = true;
    }

    /// <summary>清空商店右侧预览（关闭/刷新/购买完成后调用）。</summary>
    private void ResetShopPreview()
    {
        _selectedShopItemId = 0;
        _shopPreviewIcon.Texture = null;
        _shopPreviewName.Text = "物品预览";
        _shopPreviewMeta.Text = "";
        _shopPreviewDesc.Text = "点击左侧物品查看预览与说明。";
        _shopConfirmBuy.Disabled = true;
    }

    /// <summary>选中商店物品：仅预览，不直接购买；金币足够时启用【确定】。</summary>
    private void ShowShopItem(int itemId)
    {
        var def = _catalog.GetItem(itemId);
        _selectedShopItemId = itemId;
        string iconPath = Net.ItemIcon(itemId);
        _shopPreviewIcon.Texture = ResourceLoader.Exists(iconPath) ? GD.Load<Texture2D>(iconPath) : null;
        _shopPreviewName.Text = def.Name;

        string kind = def.Kind == ItemKind.Consumable ? "消耗品" : "装备";
        int owned = _box.GetValueOrDefault(itemId);
        string ownedText = owned > 0 ? $" ｜ 已有 {owned} 件" : "";
        int gold = _units[_mySide].Gold;
        bool affordable = gold >= def.Gold;
        _shopPreviewMeta.Text = $"{def.Gold} 金币 ｜ {kind}{ownedText}" + (affordable ? "" : " ｜ 金币不足");
        _shopPreviewDesc.Text = def.Describe;
        _shopConfirmBuy.Disabled = _autoPlay || !affordable || _shopBuying;
    }

    private async Task ConfirmBuyAsync()
    {
        if (_autoPlay || _selectedShopItemId <= 0 || _shopBuying) return;
        int itemId = _selectedShopItemId;
        var def = _catalog.GetItem(itemId);
        if (_units[_mySide].Gold < def.Gold)
            return;

        _shopBuying = true;
        _shopConfirmBuy.Disabled = true;
        try
        {
            await Net.Instance.Battle!.InvokeAsync("BuyItem", Net.Instance.Token, itemId);
            _shopBuying = false;
            RebuildShopPanel();
        }
        catch (Exception ex)
        {
            _shopBuying = false;
            AppendLog($"购买失败：{ex.Message}", "red");
            ShowShopItem(itemId);
        }
    }

    // ==================== 道具盒 / 装备 ====================

    private void OnItemBoxToggle()
    {
        if (_itemBoxPanel.Visible)
        {
            _itemBoxPanel.Visible = false;
            return;
        }
        RebuildItemBoxPanel();
        _itemBoxPanel.Visible = true;
    }

    private void RebuildItemBoxPanel()
    {
        foreach (var child in _items.GetChildren())
            child.QueueFree();

        if (_box.Count == 0)
        {
            _items.AddChild(new Label { Text = "（道具盒为空，商店回合可购买物品）" });
        }

        foreach (var (itemId, count) in _box.OrderBy(kv => kv.Key))
        {
            var def = _catalog.GetItem(itemId);
            string action = def.Kind == ItemKind.Consumable ? "使用" : "穿戴";
            var button = new Button
            {
                Text = $"[{action}] {def.Name} ×{count}",
                CustomMinimumSize = new Vector2(0, 40),
                Alignment = HorizontalAlignment.Left,
                TooltipText = UiHelpers.ItemTooltip(def, count),
            };
            string iconPath = Net.ItemIcon(itemId);
            if (!string.IsNullOrEmpty(iconPath) && ResourceLoader.Exists(iconPath))
            {
                button.Icon = GD.Load<Texture2D>(iconPath);
                button.AddThemeConstantOverride("icon_max_width", 34);
            }
            button.Pressed += () => _ = UseBoxItemAsync(itemId);
            _items.AddChild(button);
        }

        foreach (var slot in new[] { "Z", "X" })
        {
            var wornId = _equipment.GetValueOrDefault(slot);
            if (wornId is { } id)
            {
                var def = _catalog.GetItem(id);
                var button = new Button
                {
                    Text = $"[脱下{slot}槽] {def.Name}",
                    CustomMinimumSize = new Vector2(0, 36),
                    Alignment = HorizontalAlignment.Left,
                    TooltipText = UiHelpers.Wrap($"已穿戴 · {slot} 槽：{def.Name}（点击脱下）\n{def.Describe}"),
                };
                string iconPath = Net.ItemIcon(id);
                if (!string.IsNullOrEmpty(iconPath) && ResourceLoader.Exists(iconPath))
                {
                    button.Icon = GD.Load<Texture2D>(iconPath);
                    button.AddThemeConstantOverride("icon_max_width", 30);
                }
                string slotName = slot;
                button.Pressed += () => _ = SendCommand("Equip", slotName, 0);
                _items.AddChild(button);
            }
        }
    }

    private async Task UseBoxItemAsync(int itemId)
    {
        var def = _catalog.GetItem(itemId);
        try
        {
            if (def.Kind == ItemKind.Consumable)
            {
                // 消耗品：加入行动选择，点【确定】后生效
                _pendingAction = new ActionDto("item", ItemId: itemId);
                _selection.Text = $"已选择使用【{def.Name}】— 点【确定】提交（{def.Describe}）";
                _itemBoxPanel.Visible = false;
            }
            else
            {
                // 装备：直接穿戴（仅行动阶段）
                string slot = _equipment["Z"] is null ? "Z" : "X";
                await Net.Instance.Battle!.InvokeAsync("Equip", Net.Instance.Token, slot, itemId);
                AppendLog($"已装备【{def.Name}】到 {slot} 槽。", "sky");
                RebuildItemBoxPanel();
            }
        }
        catch (Exception ex)
        {
            AppendLog($"操作失败：{ex.Message}", "red");
            _selection.Text = $"操作失败：{ex.Message}";
        }
    }

    // ==================== 聊天 ====================

    private async Task SendChatAsync()
    {
        var text = _chatInput.Text.Trim();
        if (text.Length == 0) return;
        _chatInput.Text = "";
        try
        {
            await Net.Instance.Chat!.InvokeAsync("SendChat", Net.Instance.RoomId, Net.Instance.Token, text);
        }
        catch (Exception ex)
        {
            AppendLog($"发送失败：{ex.Message}", "red");
        }
    }

    // ==================== 状态更新 ====================

    private void ApplyHpDelta(string side, int delta)
    {
        var unit = _units[side];
        unit.Hp = Math.Clamp(unit.Hp + delta, 0, unit.MaxHp);
    }

    private void ApplyMpDelta(string side, int delta)
    {
        var unit = _units[side];
        unit.Mp = Math.Clamp(unit.Mp + delta, 0, unit.MaxMp);
    }

    /// <summary>
    /// 原版 BGM 切换逻辑（Fight.java death()）：按双方后备英雄数切歌。
    /// 双方均无后备=lastbattle；我方无后备对方有=lastonehero；我方有对方无=willwin；否则维持战斗轮换。
    /// </summary>
    private void UpdateBattleBgm()
    {
        var enemySide = _mySide == "A" ? "B" : "A";
        int myBench = Math.Max(0, _rosterSizes.GetValueOrDefault(_mySide) - _deaths[_mySide] - 1);
        int enemyBench = Math.Max(0, _rosterSizes.GetValueOrDefault(enemySide) - _deaths[enemySide] - 1);

        if (myBench == 0 && enemyBench == 0)
            Net.Instance.PlayLoopBgm("lastbattle");
        else if (myBench == 0 && enemyBench > 0)
            Net.Instance.PlayLoopBgm("lastonehero");
        else if (myBench > 0 && enemyBench == 0)
            Net.Instance.PlayLoopBgm("willwin");
        // 其余情况维持 fight1~3 轮换
    }

    /// <summary>右上角战绩栏：双方击杀/阵亡 + 双方下一名待上场英雄。</summary>
    private void UpdateScoreBoard()
    {
        var enemySide = _mySide == "A" ? "B" : "A";
        string NextNames(string side)
        {
            if (!_rosterNames.TryGetValue(side, out var names)) return "无";
            int idx = _deaths.GetValueOrDefault(side) + 1;
            return idx < names.Length ? string.Join("、", names.Skip(idx)) : "无";
        }
        _scoreBoard.Text =
            $"击杀 {_deaths[enemySide]} / 阵亡 {_deaths[_mySide]}   " +
            $"我方后备：{NextNames(_mySide)}   对方后备：{NextNames(enemySide)}";
    }

    /// <summary>普攻 tooltip 动态数值（基于服务器同步的有效属性）。</summary>
    private void UpdateAttackTooltip()
    {
        var mine = _units[_mySide];
        var enemy = _units[_mySide == "A" ? "B" : "A"];
        double baseDamage = Math.Max(0, mine.Attack - enemy.Defense);
        _attack.TooltipText =
            $"普通攻击\n攻击力 {mine.Attack:0} − 对方护甲 {enemy.Defense:0} ≈ {baseDamage:0} 点物理伤害\n" +
            $"（可被闪现闪避；受鹰角弓/坚韧者之盾/予恋之花/物减影响）";
    }

    /// <summary>技能 tooltip 追加实时状态：全部技能刷新结晶之力/魔法消耗版本，并叠加谢悠涵洁净点 / 刘晓释魔王怒概率。</summary>
    private void UpdateSkillTooltips()
    {
        var me = _units[_mySide];
        var heroId = me.HeroId;
        var info = _skillInfo[_mySide];
        int magicBonus = CrystalSkillText.MagicBonus(me.CrystalBranch, me.CrystalActive && me.Buffs.ContainsKey("slaughter_wind"));

        if (heroId != 0)
        {
            foreach (var (slot, button) in new[]
                     {
                         (SkillSlot.Q, _q), (SkillSlot.W, _w), (SkillSlot.E, _e), (SkillSlot.R, _r),
                     })
            {
                var skill = _catalog.GetSkill(_catalog.GetHero(heroId), slot);
                if (skill is not null)
                    button.TooltipText = CrystalSkillText.Tooltip(heroId, me.CrystalBranch, me.CrystalActive, slot, skill, magicBonus);
            }
        }

        if (heroId == 7) // 谢悠涵：Q 显示当前洁净点
        {
            var q = _catalog.GetSkill(_catalog.GetHero(7), SkillSlot.Q);
            if (q is not null)
                _q.TooltipText = UiHelpers.Wrap($"{q.Name}（魔法消耗 = 洁净点）\n当前洁净点：{info.GetValueOrDefault("purity")} / 8\n{q.Describe}");
        }
        if (heroId == 2) // 刘晓释：E 显示当前秒杀概率
        {
            var e = _catalog.GetSkill(_catalog.GetHero(2), SkillSlot.E);
            if (e is not null)
                _e.TooltipText = UiHelpers.Wrap($"{e.Name}（魔法消耗 {e.Mp}）\n当前秒杀概率：{info.GetValueOrDefault("kill_chance", 10)}%\n{e.Describe}");
        }
    }

    /// <summary>对局结束战绩表（参考原版 BalanceGame 结算窗口）。</summary>
    /// <summary>弹出复刻原版 BalanceGame 的结算窗口（读取服务器权威结算数据：ELO±/Rating/ADR/PICK/BAN）。</summary>
    private void OpenSettlement(BattleEndedEvent ended)
    {
        // 离线模式没有服务器战绩记录：直接展示本地结算面板
        if (Net.Instance.IsOffline)
        {
            ShowResultPanel(ended);
            return;
        }
        var scene = ResourceLoader.Exists("res://scenes/Settlement.tscn")
            ? ResourceLoader.Load<PackedScene>("res://scenes/Settlement.tscn")
            : null;
        if (scene?.Instantiate() is SettlementWindow win)
        {
            win.Name = "SettlementWindow";
            win.RoomId = Net.Instance.RoomId;
            win.Token = Net.Instance.Token;
            win.MySide = _mySide;
            win.Exclusive = true;
            win.ExportLogText = BuildExportLogText($"结果：{ResultWinnerText(ended)}（{ResultReasonText(ended)}）");
            AddChild(win);
            win.PopupCentered();
        }
        else
        {
            ShowResultPanel(ended);
        }
    }

    private string ResultWinnerText(BattleEndedEvent ended) =>
        ended.Winner is null ? "平局" : (ended.Winner.Value.ToString() == _mySide ? "胜利" : "败北");

    private string ResultReasonText(BattleEndedEvent ended) => ended.Reason switch
    {
        VictoryReason.Annihilation => ended.Winner is { } w && w.ToString() == _mySide
            ? "对方英雄全部阵亡"
            : "我方英雄全部阵亡",
        VictoryReason.RoundExhausted => "回合耗尽判定",
        VictoryReason.Surrender => ended.Winner is { } w2 && w2.ToString() == _mySide
            ? "对方投降"
            : "我方投降",
        VictoryReason.Disconnect => ended.Winner is { } w3 && w3.ToString() == _mySide
            ? "对方掉线"
            : "我方掉线",
        _ => EndReasonText(ended.Reason),
    };

    /// <summary>胜负原因中文（日志与摘要共用，避免输出英文枚举名）。</summary>
    private static string EndReasonText(VictoryReason reason) => reason switch
    {
        VictoryReason.Annihilation => "全灭",
        VictoryReason.RoundExhausted => "回合耗尽",
        VictoryReason.Surrender => "投降",
        VictoryReason.Disconnect => "掉线",
        _ => "未知原因",
    };

    /// <summary>放弃行动原因中文（服务端原因码 → 可读中文，不向日志暴露英文码）。</summary>
    private static string SkipReasonText(string reason)
    {
        const string blockedByRevival = "control_blocked_by_revival:";
        const string blockedByBanquet = "control_blocked_by_banquet:";
        if (reason.StartsWith(blockedByRevival, StringComparison.Ordinal))
            return $"被【复苏】免疫抵挡了【{reason[blockedByRevival.Length..]}】的控制";
        if (reason.StartsWith(blockedByBanquet, StringComparison.Ordinal))
            return $"【夜宴之声】抵挡了【{reason[blockedByBanquet.Length..]}】的控制";
        return reason switch
        {
            "control_status" => "处于【完全行动不能】或【行动受限】状态，无法行动",
            "timeout" => "行动超时，自动放弃",
            "dead" => "已阵亡",
            "give_up" => "主动放弃",
            _ => Zytter.Core.Common.RuleViolationText.Describe(reason),
        };
    }

    private void ShowResultPanel(BattleEndedEvent ended)
    {
        var enemySide = _mySide == "A" ? "B" : "A";
        string winnerText = ResultWinnerText(ended);
        string reasonText = ResultReasonText(ended);
        string statsText =
            $"第 {_roundNumber} 回合结束\n" +
            $"我方：击杀 {_deaths[enemySide]}，阵亡 {_deaths[_mySide]}，金币 {_units[_mySide].Gold}\n" +
            $"对方：击杀 {_deaths[_mySide]}，阵亡 {_deaths[enemySide]}，金币 {_units[enemySide].Gold}";
        GetNode<Label>("%ResultTitle").Text = winnerText;
        GetNode<Label>("%ResultTitle").AddThemeColorOverride("font_color",
            winnerText == "胜利" ? new Color(0.62f, 0.85f, 0.66f) : new Color(0.9f, 0.35f, 0.4f));
        GetNode<Label>("%ResultReason").Text = $"（{reasonText}）";
        GetNode<Label>("%ResultStats").Text = statsText;
        _exportLogText = BuildExportLogText($"结果：{winnerText}（{reasonText}）\n{statsText}");
        _resultExportHint.Visible = false;
        _resultPanel.Visible = true;
    }

    /// <summary>原版式 Buff 图标行：一排小图标，悬停显示名称/说明/层数/剩余回合。
    /// 若 Buff 名与某技能同名（原版 Buff 即技能名简写），tooltip 附带该技能完整说明。</summary>
    private void RebuildBuffIcons()
    {
        foreach (var (side, container) in new[] { (_mySide, _selfBuffs), (_mySide == "A" ? "B" : "A", _enemyBuffs) })
        {
            foreach (var child in container.GetChildren())
                child.QueueFree();
            var unit = _units[side];
            foreach (var (buffId, stacks) in unit.Buffs.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                // 图标规则：状态自带图标优先；否则使用对应技能图标；tooltip 保留完整说明，不再用名字文字当图标
                string iconPath = ResolveBuffIconPath(buffId);
                string tooltip = BuildBuffTooltip(side, buffId, stacks, unit);
                if (!string.IsNullOrEmpty(iconPath) && ResourceLoader.Exists(iconPath))
                {
                    var rect = new TextureRect
                    {
                        CustomMinimumSize = new Vector2(28, 28),
                        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                        MouseFilter = Control.MouseFilterEnum.Stop,
                        TooltipText = tooltip,
                    };
                    rect.Texture = GD.Load<Texture2D>(iconPath);
                    container.AddChild(rect);
                }
                else
                {
                    // 图标完全缺失时的最后兜底：仅符号占位（不显示技能名/状态名），悬停仍有完整说明
                    var label = new Label
                    {
                        Text = "◆",
                        CustomMinimumSize = new Vector2(28, 28),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        MouseFilter = Control.MouseFilterEnum.Stop,
                        TooltipText = tooltip,
                    };
                    container.AddChild(label);
                }
            }
        }
    }

    /// <summary>Buff 图标路径：状态图标优先，缺失时回退为同名技能图标。</summary>
    private string ResolveBuffIconPath(string buffId)
    {
        string path = Net.BuffIcon(buffId);
        if (!string.IsNullOrEmpty(path) && ResourceLoader.Exists(path)) return path;
        var def = _catalog.GetBuff(buffId);
        var skill = _catalog.Skills.Values.FirstOrDefault(s => s.Name == def.Name);
        if (skill is not null)
        {
            var hero = _catalog.Heroes.Values.FirstOrDefault(h => h.Name == skill.Hero);
            if (hero is not null)
            {
                foreach (var slot in new[] { SkillSlot.Q, SkillSlot.W, SkillSlot.E, SkillSlot.R })
                {
                    var s = _catalog.GetSkill(hero, slot);
                    if (s is null || s.Id != skill.Id) continue;
                    string skillPath = Net.SkillIcon(hero.Id, slot);
                    if (ResourceLoader.Exists(skillPath)) return skillPath;
                }
            }
        }
        return "";
    }

    private Texture2D? ResolveBuffIconTexture(string buffId)
    {
        string path = ResolveBuffIconPath(buffId);
        return !string.IsNullOrEmpty(path) && ResourceLoader.Exists(path) ? GD.Load<Texture2D>(path) : null;
    }

    private Texture2D? ResolveSkillIconTexture(int heroId, int skillId)
    {
        if (heroId == 0) return null;
        var hero = _catalog.GetHero(heroId);
        foreach (var slot in new[] { SkillSlot.Q, SkillSlot.W, SkillSlot.E, SkillSlot.R })
        {
            var s = _catalog.GetSkill(hero, slot);
            if (s is null || s.Id != skillId) continue;
            string path = Net.SkillIcon(heroId, slot);
            if (ResourceLoader.Exists(path)) return GD.Load<Texture2D>(path);
        }
        return null;
    }

    private string BuildBuffTooltip(string side, string buffId, int stacks, Unit unit)
    {
        var def = _catalog.GetBuff(buffId);
        string duration = BuffDurationText(side, buffId, stacks, unit);
        string text = $"【{def.Name}】{(stacks > 1 ? $"×{stacks}" : "")}\n{duration}\n{def.Desc}";
        var skill = _catalog.Skills.Values.FirstOrDefault(s => s.Name == def.Name);
        if (skill is not null)
            text += $"\n\n技能说明：{skill.Describe}";
        return UiHelpers.Wrap(text);
    }

    /// <summary>
    /// 计算 Buff 图标 tooltip 中的持续文案：
    /// 限时 Buff 显示「剩余 N 回合」；公主号令显示剩余禁卫军数量；
    /// 层数型无回合 Buff（如灼烧）显示「×N 层」；其余永久型显示「永久」。
    /// </summary>
    private string BuffDurationText(string side, string buffId, int stacks, Unit unit)
    {
        if (buffId == "princess_order")
        {
            int guards = _skillInfo[side].TryGetValue("guards", out int g) ? g : stacks;
            return $"禁卫军 ×{guards}";
        }

        if (unit.BuffDurations.TryGetValue(buffId, out int d) && d >= 0)
            return $"剩余 {d} 回合";

        return stacks > 1 ? $"×{stacks} 层" : "永久";
    }

    /// <summary>动态角色属性 tooltip：有效属性（含装备/技能加成）+ 装备 + 金币。</summary>
    private string DynamicHeroTooltip(string side)
    {
        var unit = _units[side];
        if (unit.HeroId == 0)
            return "等待对局开始…";
        var parts = new List<string> { $"{unit.Name}（{_catalog.GetHero(unit.HeroId).Ename}）" };
        parts.Add($"生命 {unit.Hp}/{unit.MaxHp}  魔法 {unit.Mp}/{unit.MaxMp}");
        parts.Add($"攻击 {unit.Attack:0}  护甲 {unit.Defense:0}  魔抗 {unit.MagicDefense:0}  行动力 {unit.ActionPower:0}");
        parts.Add($"金币 {unit.Gold}");

        var sideEquip = _equipmentBySide[side];
        var worn = new List<string>();
        foreach (var (slot, id) in sideEquip)
        {
            if (id is { } itemId)
                worn.Add($"{slot}:{_catalog.GetItem(itemId).Name}");
        }
        parts.Add(worn.Count > 0 ? $"装备：{string.Join("、", worn)}" : "装备：无");

        if (unit.CrystalActive)
        {
            var crystalTexts = CrystalBranchTexts(unit.HeroId);
            string crystalText = unit.CrystalBranch >= 1 && unit.CrystalBranch <= crystalTexts.Length
                ? crystalTexts[unit.CrystalBranch - 1]
                : $"分支 {unit.CrystalBranch}";
            parts.Add($"结晶之力：{crystalText}");
        }
        if (unit.Buffs.Count > 0)
            parts.Add($"Buff：{string.Join("、", unit.Buffs.Keys.Select(id => _catalog.GetBuff(id).Name))}");
        if (unit.Status != CombatStatus.None)
            parts.Add($"状态：{StatusText(unit.Status)}");
        return UiHelpers.Wrap(string.Join("\n", parts));
    }

    private void UpdateAllLabels()
    {
        var mine = _units[_mySide];
        string enemySide = _mySide == "A" ? "B" : "A";
        var enemy = _units[enemySide];

        // 每次事件处理后立即刷新普攻/技能动态提示（修复第一回合开始前攻击力文本未刷新）
        UpdateAttackTooltip();
        UpdateSkillTooltips();

        _selfName.Text = $"我方：{mine.Name}";
        _selfHp.MaxValue = Math.Max(1, mine.MaxHp);
        _selfHp.Value = mine.Hp;
        _selfMp.MaxValue = Math.Max(1, mine.MaxMp);
        _selfMp.Value = mine.Mp;
        _selfPortrait.TooltipText = DynamicHeroTooltip(_mySide);
        _enemyPortrait.TooltipText = DynamicHeroTooltip(enemySide);

        _enemyName.Text = $"对方：{enemy.Name}";
        _enemyHp.MaxValue = Math.Max(1, enemy.MaxHp);
        _enemyHp.Value = enemy.Hp;
        _enemyMp.MaxValue = Math.Max(1, enemy.MaxMp);
        _enemyMp.Value = enemy.Mp;

        // 双方使用同一套数据面板（属性/金币数值滚动 + 装备图标栏）
        SyncRollTargets(mine, enemy);
        UpdateEquipIcons(_selfEquip, _mySide, true);
        UpdateEquipIcons(_enemyEquip, enemySide, false);

        if (_buffVersion > 0 || !_buffIconsBuilt)
        {
            RebuildBuffIcons();
            _buffIconsBuilt = true;
        }

        bool battleLive = _currentPhase != BattlePhase.Ended;
        _fx.SetHealth(true, mine.Hp, mine.MaxHp, battleLive && mine.Hp > 0);
        _fx.SetHealth(false, enemy.Hp, enemy.MaxHp, battleLive && enemy.Hp > 0);
    }

    // ==================== 属性面板数值滚动 / 装备图标 ====================

    private void SyncRollTargets(Unit mine, Unit enemy)
    {
        SetRollTargets(_selfRoll, mine);
        SetRollTargets(_enemyRoll, enemy);
        if (!_rollInit)
        {
            SnapRoll(_selfRoll);
            SnapRoll(_enemyRoll);
            _rollInit = true;
        }
        RefreshRolledLabels();
    }

    private static void SetRollTargets(PanelRoll r, Unit u)
    {
        r.THp = u.Hp;
        r.TMaxHp = u.MaxHp;
        r.TMp = u.Mp;
        r.TMaxMp = u.MaxMp;
        r.TAtk = u.Attack;
        r.TDef = u.Defense;
        r.TAdf = u.MagicDefense;
        r.TMove = u.ActionPower;
        r.TGold = u.Gold;
    }

    private static void SnapRoll(PanelRoll r)
    {
        r.Hp = r.THp;
        r.MaxHp = r.TMaxHp;
        r.Mp = r.TMp;
        r.MaxMp = r.TMaxMp;
        r.Atk = r.TAtk;
        r.Def = r.TDef;
        r.Adf = r.TAdf;
        r.Move = r.TMove;
        r.Gold = r.TGold;
    }

    private void UpdateRollingDisplay(double delta)
    {
        if (!_rollInit) return;
        bool changed = MoveRollPanel(_selfRoll, delta);
        changed |= MoveRollPanel(_enemyRoll, delta);
        if (changed) RefreshRolledLabels();
    }

    private static bool MoveRollPanel(PanelRoll r, double delta)
    {
        bool changed = false;
        changed |= MoveRoll(ref r.Hp, r.THp, delta);
        changed |= MoveRoll(ref r.MaxHp, r.TMaxHp, delta);
        changed |= MoveRoll(ref r.Mp, r.TMp, delta);
        changed |= MoveRoll(ref r.MaxMp, r.TMaxMp, delta);
        changed |= MoveRoll(ref r.Atk, r.TAtk, delta);
        changed |= MoveRoll(ref r.Def, r.TDef, delta);
        changed |= MoveRoll(ref r.Adf, r.TAdf, delta);
        changed |= MoveRoll(ref r.Move, r.TMove, delta);
        changed |= MoveRoll(ref r.Gold, r.TGold, delta);
        return changed;
    }

    private static bool MoveRoll(ref double current, double target, double delta)
    {
        if (Math.Abs(target - current) < 0.001)
        {
            if (current == target) return false;
            current = target;
            return true;
        }
        double speed = Math.Max(18.0, Math.Abs(target - current) * 9.0);
        double step = speed * delta;
        if (Math.Abs(target - current) <= step) current = target;
        else current += Math.Sign(target - current) * step;
        return true;
    }

    private static int RoundRoll(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);

    private void RefreshRolledLabels()
    {
        _selfHpText.Text = $"{RoundRoll(_selfRoll.Hp)} / {RoundRoll(_selfRoll.MaxHp)}";
        _selfMpText.Text = $"{RoundRoll(_selfRoll.Mp)} / {RoundRoll(_selfRoll.MaxMp)}";
        _selfMeta.Text = FormatRollMeta(_selfRoll, _units[_mySide].Status);

        string enemySide = _mySide == "A" ? "B" : "A";
        _enemyHpText.Text = $"{RoundRoll(_enemyRoll.Hp)} / {RoundRoll(_enemyRoll.MaxHp)}";
        _enemyMpText.Text = $"{RoundRoll(_enemyRoll.Mp)} / {RoundRoll(_enemyRoll.MaxMp)}";
        _enemyStatus.Text = FormatRollMeta(_enemyRoll, _units[enemySide].Status);
    }

    private static string FormatRollMeta(PanelRoll r, CombatStatus status)
    {
        string meta = $"攻 {RoundRoll(r.Atk)} ｜ 护甲 {RoundRoll(r.Def)} ｜ 魔抗 {RoundRoll(r.Adf)} ｜ 行动 {RoundRoll(r.Move)} ｜ 金币 {RoundRoll(r.Gold)}";
        if (status != CombatStatus.None)
            meta += $" ｜ 状态：{StatusText(status)}";
        return meta;
    }

    /// <summary>装备图标栏（双方共用）：已穿戴装备以图标显示并带 tooltip；新增装备时图标脉冲高亮。</summary>
    private void UpdateEquipIcons(HBoxContainer container, string side, bool isSelf)
    {
        var sideEquip = _equipmentBySide[side];
        string sig = $"{sideEquip.GetValueOrDefault("Z")?.ToString() ?? "-"}, {sideEquip.GetValueOrDefault("X")?.ToString() ?? "-"}";
        bool built = isSelf ? _equipIconsBuilt : _enemyEquipBuilt;
        string oldSig = isSelf ? _equipSig : _enemyEquipSig;
        if (built && sig == oldSig) return;

        string oldZ = "-", oldX = "-";
        if (built)
        {
            var oldParts = oldSig.Split(',');
            if (oldParts.Length == 2)
            {
                oldZ = oldParts[0].Trim();
                oldX = oldParts[1].Trim();
            }
        }
        bool initial = !built;
        if (isSelf)
        {
            _equipIconsBuilt = true;
            _equipSig = sig;
        }
        else
        {
            _enemyEquipBuilt = true;
            _enemyEquipSig = sig;
        }

        foreach (var child in container.GetChildren())
            child.QueueFree();

        foreach (var slot in new[] { "Z", "X" })
        {
            if (sideEquip.GetValueOrDefault(slot) is not int itemId) continue;
            var def = _catalog.GetItem(itemId);
            var rect = new TextureRect
            {
                CustomMinimumSize = new Vector2(30, 30),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                MouseFilter = Control.MouseFilterEnum.Stop,
                TooltipText = UiHelpers.Wrap($"{(isSelf ? "我方" : "敌方")} {slot} 槽 · {def.Name}\n{def.Describe}"),
            };
            string iconPath = Net.ItemIcon(itemId);
            if (!string.IsNullOrEmpty(iconPath) && ResourceLoader.Exists(iconPath))
                rect.Texture = GD.Load<Texture2D>(iconPath);
            else
                rect.AddChild(new Label { Text = "◆", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            container.AddChild(rect);

            string oldForSlot = slot == "Z" ? oldZ : oldX;
            if (!initial && oldForSlot != itemId.ToString())
                PulseEquipIcon(rect);
        }
    }

    private void PulseEquipIcon(Control icon)
    {
        icon.PivotOffset = new Vector2(15, 15);
        icon.Scale = new Vector2(1.45f, 1.45f);
        icon.Modulate = new Color(1f, 0.9f, 0.5f, 1f);
        var tween = CreateTween();
        tween.SetParallel(true);
        tween.TweenProperty(icon, "scale", Vector2.One, 0.34).SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(icon, "modulate", Colors.White, 0.46);
    }

    /// <summary>道具/装备飞行起点：道具盒面板打开取面板中心，否则取道具盒按钮中心（转换为特效层坐标）。</summary>
    private Vector2 ItemFlyOrigin()
    {
        Vector2 global = _itemBoxPanel.Visible
            ? _itemBoxPanel.GetGlobalRect().GetCenter()
            : _itemBoxBtn.GetGlobalRect().GetCenter();
        return global - _fx.GetGlobalRect().Position;
    }

    private static string StatusText(CombatStatus status)
    {
        var parts = new List<string>();
        if (status.Has(CombatStatus.Incapacitated)) parts.Add("完全行动不能");
        if (status.Has(CombatStatus.Limited)) parts.Add("行动受限");
        if (status.Has(CombatStatus.Disarmed)) parts.Add("攻击不能");
        if (status.Has(CombatStatus.Silenced)) parts.Add("施法不能");
        if (status.Has(CombatStatus.Pacified)) parts.Add("战斗不能");
        return parts.Count > 0 ? string.Join("+", parts) : "";
    }

    private void SetActionsEnabled(bool enabled)
    {
        bool manual = enabled && !_autoPlay;
        foreach (var button in new[] { _q, _w, _e, _r, _attack, _confirm })
            button.Disabled = !manual;
        _skip.Disabled = _autoPlay;
        _itemBoxBtn.Disabled = _autoPlay;
    }

    private async void OnAutoPlayToggled(bool pressed)
    {
        try
        {
            await Net.Instance.Battle!.InvokeAsync("SetAutoPlay", Net.Instance.Token, pressed);
        }
        catch (Exception ex)
        {
            AppendLog($"切换托管失败：{ex.Message}", "red");
            _autoPlayBtn.SetPressedNoSignal(_autoPlay);
        }
    }

    /// <summary>同步托管按钮/可用状态（开启托管后由服务器或离线宿主自动决策）。</summary>
    private void ApplyAutoPlayUi()
    {
        _autoPlayBtn.SetPressedNoSignal(_autoPlay);
        _autoPlayBtn.Text = _autoPlay ? "托管中" : "托管";
        _autoPlayBtn.TooltipText = _autoPlay
            ? "托管中：AI 自动行动/购物/穿戴/结晶选择，点击可取消"
            : "开启托管：由 AI 自动行动、商店购物、穿戴装备、复苏与选择结晶之力（可随时取消）";
        SetActionsEnabled(_inActionPhase && !_actionLocked);
        _shopConfirmBuy.Disabled = _autoPlay || _shopBuying || _selectedShopItemId <= 0;
        _branch1.Disabled = _autoPlay;
        _branch2.Disabled = _autoPlay;
        _branch3.Disabled = _autoPlay;
        if (_autoPlay)
        {
            _crystalPanel.Visible = false;
            if (_inActionPhase && !_actionLocked)
                _selection.Text = "托管中：AI 正在自动行动（点击【托管中】可取消）";
        }
        else if (_inActionPhase && !_actionLocked && _pendingAction is null)
        {
            _selection.Text = "点击技能/普攻选择本回合行动，再点【确定】提交";
        }
        if (_autoPlay || _currentPhase != BattlePhase.Prepare)
            _revivePanel.Visible = false;
    }

    /// <summary>准备阶段（励兵秣马）询问是否使用复苏类道具解除行动受限/完全行动不能等不良效果。</summary>
    private void RefreshRevivePrompt()
    {
        if (_currentPhase != BattlePhase.Prepare || _autoPlay || Net.Instance.IsBot)
        {
            _revivePanel.Visible = false;
            return;
        }
        var status = _units[_mySide].Status;
        bool locked = status.Has(CombatStatus.Incapacitated) || status.Has(CombatStatus.Limited);
        bool hasRevive = _box.GetValueOrDefault(5) > 0;
        bool hasRevivePlus = _box.GetValueOrDefault(6) > 0;
        if (!locked || (!hasRevive && !hasRevivePlus))
        {
            _revivePanel.Visible = false;
            return;
        }
        string reason = status.Has(CombatStatus.Incapacitated) ? "完全行动不能" : "行动受限";
        GetNode<Label>("%ReviveLabel").Text =
            $"检测到【{reason}】：是否使用复苏类道具解除全部不良效果，并在下一回合内免受【完全行动不能】【行动受限】【战斗不能】的控制？";
        var use = GetNode<Button>("%ReviveUse");
        use.Disabled = !hasRevive;
        use.Text = hasRevive ? $"复苏胶囊 ×{_box.GetValueOrDefault(5)}" : "复苏胶囊（无）";
        var plus = GetNode<Button>("%RevivePlus");
        plus.Disabled = !hasRevivePlus;
        plus.Text = hasRevivePlus ? $"高级复苏胶囊 ×{_box.GetValueOrDefault(6)}" : "高级复苏胶囊（无）";
        _revivePanel.Visible = true;
    }

    private void SendReviveChoice(int choice)
    {
        _revivePanel.Visible = false;
        _ = SendCommand("ReviveChoice", choice);
    }

    private async Task SendCommand(string method, params object?[] args)
    {
        try
        {
            var allArgs = new object?[] { Net.Instance.Token }.Concat(args).ToArray();
            await Net.Instance.Battle!.InvokeCoreAsync(method, typeof(object), allArgs, CancellationToken.None);
        }
        catch (Exception ex)
        {
            AppendLog($"{CommandDisplayName(method)}失败：{ex.Message}", "red");
        }
    }

    private static string CommandDisplayName(string method) => method switch
    {
        "Equip" => "装备",
        "ChooseCrystal" => "结晶之力",
        "Surrender" => "投降",
        "ReviveChoice" => "复苏",
        "Pause" => "暂停",
        "SetAutoPlay" => "托管",
        _ => method,
    };

    private void OnBackPressed() => GetTree().ChangeSceneToFile("res://scenes/MainMenu.tscn");

    private string SideName(BattleSide side) => side.ToString() == _mySide ? "我方" : "对方";

    private static string PhaseName(BattlePhase phase) => phase switch
    {
        BattlePhase.Warmup => "热身",
        BattlePhase.Shop => "商店",
        BattlePhase.Prepare => "励兵秣马",
        BattlePhase.Action => "运筹帷幄",
        BattlePhase.Resolving => "兵戎相见",
        BattlePhase.Ended => "结束",
        _ => phase.ToString(),
    };

    /// <summary>追加日志（BBCode 着色：red/green/gold/sky 等，默认白色）。</summary>
    private void AppendLog(string text, string color = "white")
    {
        _logLines.Add(text);
        _log.AppendText($"[color={color}]{text}[/color]\n");
        if (Net.Instance.IsBot)
            GD.Print($"[bot][{_mySide}] {text}");
    }

    /// <summary>生成可导出的完整对局日志文本（头部元信息 + 结算摘要 + 全部对局历史）。</summary>
    private string BuildExportLogText(string resultSummary)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("学园激斗事件簿（Zytter）· 对局日志");
        sb.AppendLine($"导出时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"服务器：{Net.Instance.ServerUrl}{(Net.Instance.IsOffline ? "（离线模式）" : "")}");
        sb.AppendLine($"对局编号：{Net.Instance.RoomId}");
        sb.AppendLine($"我方视角：{_mySide} 方 ｜ 回合：第 {_roundNumber} 回合");
        if (!string.IsNullOrWhiteSpace(resultSummary))
        {
            foreach (string line in resultSummary.Split('\n'))
                sb.AppendLine(line);
        }
        sb.AppendLine(new string('=', 48));
        foreach (string line in _logLines)
            sb.AppendLine(line);
        return sb.ToString();
    }

    /// <summary>离线/本地结算面板的「导出日志」：写出 zytter-{时间}.txt 并在面板显示路径。</summary>
    private void OnExportLogPressed()
    {
        string content = string.IsNullOrWhiteSpace(_exportLogText)
            ? BuildExportLogText("结果：对局已结束")
            : _exportLogText;
        if (MatchLogExport.TryExport(content, out string path, out string error))
            _resultExportHint.Text = string.IsNullOrEmpty(error)
                ? $"日志已导出：{path}"
                : $"日志已导出：{path}（{error}）";
        else
            _resultExportHint.Text = $"导出失败：{error}";
        _resultExportHint.Visible = true;
    }
}
