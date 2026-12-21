using Godot;
using Microsoft.AspNetCore.SignalR.Client;
using Zytter.Core.Data;
using Zytter.Core.Drafting;

namespace Zytter.Client;

/// <summary>禁选快照 DTO（与服务端 DraftSnapshotDto 形状一致）。</summary>
public sealed record DraftSnapshotDto(
    Guid RoomId, string Side, string Phase, int StepIndex, double StepRemainingSeconds,
    int[] HeroPool, int[] BansA, int[] BansB, int[] PicksA, int[] PicksB);

/// <summary>
/// 禁选（B/P）界面：4 BAN + 6 PICK + 排序。服务器权威驱动，界面实时显示
/// 双方禁/选槽位（带头像）、倒计时；排序阶段用三个下拉框决定出场顺序（同原版 SortHero）。
/// </summary>
public partial class Draft : Control
{
    private Label _status = null!;
    private Label _timer = null!;
    private GridContainer _pool = null!;
    private HBoxContainer _myBanSlots = null!;
    private HBoxContainer _myPickSlots = null!;
    private HBoxContainer _enemyBanSlots = null!;
    private HBoxContainer _enemyPickSlots = null!;
    private VBoxContainer _orderBox = null!;
    private Button _confirmOrder = null!;
    private Control _content = null!;
    private Label _hint = null!;

    // 右侧英雄预览面板（点击候选英雄先预览，点【确定】才提交禁用/选用）
    private Label _previewName = null!;
    private TextureRect _previewPortrait = null!;
    private Label _previewStats = null!;
    private RichTextLabel _previewSkills = null!;
    private Button _confirmHero = null!;
    private Button _skipBan = null!;
    private int _selectedHeroId;
    private bool _acting; // 提交禁用/选用请求期间防重复点击
    private bool _skipUsedThisTurn; // 本次禁用已使用「跳过」：每次禁用只允许跳过 1 次

    private readonly System.Collections.Concurrent.ConcurrentQueue<DraftEvent> _pending = new();
    private readonly GameDataCatalog _catalog = GameDataCatalog.LoadDefault();

    private string _mySide = "A";
    private bool _myTurn;
    private string _currentKind = "";
    private bool _orderingPhase;
    private bool _completed;
    private double _stepRemaining;

    // 掉线重连浮层
    private Control _reconnectOverlay = null!;
    private Label _reconnectCountdown = null!;
    private Button _reconnectRetry = null!;
    private bool _reconnecting;
    private bool _reconnectInFlight;
    private double _reconnectRemaining;
    private readonly HashSet<int> _removed = new();
    private readonly List<int> _myBans = new();
    private readonly List<int> _enemyBans = new();
    private readonly List<int> _myPicks = new();
    private readonly List<int> _enemyPicks = new();
    private readonly List<OptionButton> _orderButtons = new();

    public override void _Ready()
    {
        _status = GetNode<Label>("%Status");
        _timer = GetNode<Label>("%Timer");
        _pool = GetNode<GridContainer>("%Pool");
        _myBanSlots = GetNode<HBoxContainer>("%MyBanSlots");
        _myPickSlots = GetNode<HBoxContainer>("%MyPickSlots");
        _enemyBanSlots = GetNode<HBoxContainer>("%EnemyBanSlots");
        _enemyPickSlots = GetNode<HBoxContainer>("%EnemyPickSlots");
        _orderBox = GetNode<VBoxContainer>("%OrderBox");
        _confirmOrder = GetNode<Button>("%ConfirmOrder");
        _content = GetNode<Control>("%Content");
        _hint = GetNode<Label>("%Hint");
        _previewName = GetNode<Label>("%PreviewName");
        _previewPortrait = GetNode<TextureRect>("%PreviewPortrait");
        _previewStats = GetNode<Label>("%PreviewStats");
        _previewSkills = GetNode<RichTextLabel>("%PreviewSkills");
        _confirmHero = GetNode<Button>("%ConfirmHero");
        _skipBan = GetNode<Button>("%SkipBan");
        _reconnectOverlay = GetNode<Control>("%ReconnectOverlay");
        _reconnectCountdown = GetNode<Label>("%ReconnectCountdown");
        _reconnectRetry = GetNode<Button>("%ReconnectRetry");
        _reconnectRetry.Pressed += () =>
        {
            if (_reconnectInFlight) return;
            _reconnectRemaining = 0;
            _ = AttemptReconnectAsync();
        };

        _confirmOrder.Pressed += () => _ = SubmitOrderAsync();
        _confirmHero.Pressed += OnConfirmHero;
        _skipBan.Pressed += OnSkipBanPressed;
        ResetPreview();
        Net.Instance.PlayDraftBgm();
        _ = JoinDraftAsync();
    }

    public override void _Process(double delta)
    {
        if (_stepRemaining > 0)
        {
            _stepRemaining -= delta;
            _timer.Text = $"剩余 {Math.Max(0, Math.Ceiling(_stepRemaining)):0} 秒";
        }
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
    }

    private async Task JoinDraftAsync(bool rejoin = false)
    {
        var net = Net.Instance;
        try
        {
            await net.EnsureLobbyAsync();
            net.Lobby!.On<DraftEvent[]>("DraftEvents", OnDraftEvents);

            var snap = await net.Lobby!.InvokeAsync<DraftSnapshotDto>(
                "DraftJoin", net.RoomId, net.Token);

            _mySide = snap.Side;
            _removed.Clear();
            _myBans.Clear();
            _enemyBans.Clear();
            _myPicks.Clear();
            _enemyPicks.Clear();
            foreach (var id in snap.BansA.Concat(snap.BansB).Concat(snap.PicksA).Concat(snap.PicksB))
                _removed.Add(id);
            _myBans.AddRange(snap.BansA);
            _enemyBans.AddRange(snap.BansB);
            _myPicks.AddRange(snap.PicksA);
            _enemyPicks.AddRange(snap.PicksB);
            RebuildPool();
            RebuildSlots();
            AppendStatus($"你是 {(_mySide == "A" ? "房主·先手" : "后手")} 方（左边为对方，下方为你）");
            if (rejoin)
            {
                _reconnecting = false;
                _reconnectInFlight = false;
                _reconnectOverlay.Visible = false;
                AppendStatus("已重新连接，恢复禁选。");
            }
        }
        catch (Exception ex)
        {
            if (rejoin)
            {
                GD.PrintErr($"[draft] 重连失败：{ex.Message}");
                _reconnectInFlight = false;
                _reconnectRemaining = 5;
                _reconnectCountdown.Text = "连接失败，5 秒后自动重试……";
                return;
            }
            AppendStatus($"加入禁选失败：{ex.Message}");
            if (Net.IsConnectivityError(ex))
            {
                Net.Instance.NotifyServerLost("无法连接服务器（服务器可能已关闭），请重新登录。");
                return;
            }
            _ = Task.Run(async () =>
            {
                await Task.Delay(3000);
                CallDeferred(nameof(BackToMenu));
            });
        }
    }

    /// <summary>连接断开（由 Net 通知）：不返回主界面，停留在禁选界面自动重连。</summary>
    public void OnHubConnectionLost(string hubName)
    {
        if (_completed || _reconnecting) return;
        _reconnecting = true;
        _reconnectInFlight = false;
        _reconnectRemaining = 5;
        _reconnectOverlay.Visible = true;
        _reconnectOverlay.MoveToFront();
        _reconnectCountdown.Text = "5 秒后自动重试……";
        AppendStatus("与服务器的连接已断开，正在尝试重新连接……");
    }

    private async Task AttemptReconnectAsync()
    {
        if (_reconnectInFlight) return;
        _reconnectInFlight = true;
        _reconnectCountdown.Text = "正在重试连接……";
        try
        {
            await Net.Instance.ReconnectGameAsync();
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            // DraftJoin 会重放全部历史事件并由快照校正，重新订阅后直接重新加入
            await JoinDraftAsync(rejoin: true);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[draft] 重连失败：{ex.Message}");
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            _reconnectInFlight = false;
            _reconnectRemaining = 5;
            _reconnectCountdown.Text = "连接失败，5 秒后自动重试……";
        }
    }

    private Task OnDraftEvents(DraftEvent[] events)
    {
        foreach (var e in events)
            _pending.Enqueue(e);
        CallDeferred(nameof(DrainEvents));
        return Task.CompletedTask;
    }

    private void DrainEvents()
    {
        while (_pending.TryDequeue(out var e))
            HandleEvent(e);
        RebuildPool();
        RebuildSlots();
    }

    private void HandleEvent(DraftEvent e)
    {
        switch (e)
        {
            case DraftStartedEvent started:
                Net.Instance.PlaySfx("gamematchisready");
                AppendStatus("禁选开始！双方各禁用 2 名英雄（房主先手）。");
                break;

            case DraftStepChangedEvent step:
                _currentKind = step.Kind;
                _orderingPhase = false;
                _myTurn = step.Side == _mySide;
                _stepRemaining = step.TimeoutSeconds;
                _skipUsedThisTurn = false; // 新的一次禁用/选用步骤：跳过资格重置（每次禁用最多跳过 1 次）
                string who = _myTurn ? "你" : "对方";
                string action = step.Kind == "ban" ? "禁用" : "选用";
                AppendStatus($"轮到{who}{action}一名英雄");
                _confirmOrder.Visible = false;
                _orderBox.Visible = false;
                _content.Visible = true;
                _skipBan.Visible = _myTurn && step.Kind == "ban";
                _skipBan.Disabled = !_skipBan.Visible;
                _hint.Text = step.Kind == "ban" && _myTurn
                    ? "点击候选英雄查看大图与属性技能，再点右侧【确定】禁用；不想禁用可点【跳过禁用（不禁）】"
                    : "点击候选英雄查看大图与属性技能，再点右侧【确定】提交：禁用阶段 = 禁掉该英雄；选用阶段 = 选其出战";
                ResetPreview();
                if (Net.Instance.IsBot && _myTurn)
                    _ = BotActAsync(step.Kind);
                break;

            case HeroBannedEvent ban:
                if (ban.HeroId != 0) _removed.Add(ban.HeroId);
                if (ban.Side == _mySide) { if (!_myBans.Contains(ban.HeroId)) _myBans.Add(ban.HeroId); }
                else if (!_enemyBans.Contains(ban.HeroId)) _enemyBans.Add(ban.HeroId);
                AppendStatus($"{SideName(ban.Side)}禁用了 {(ban.HeroId == 0 ? "（弃权）" : _catalog.GetHero(ban.HeroId).Name)}");
                break;

            case HeroPickedEvent pick:
                if (pick.HeroId != 0) _removed.Add(pick.HeroId);
                if (pick.Side == _mySide) { if (!_myPicks.Contains(pick.HeroId)) _myPicks.Add(pick.HeroId); }
                else if (!_enemyPicks.Contains(pick.HeroId)) _enemyPicks.Add(pick.HeroId);
                AppendStatus($"{SideName(pick.Side)}选用了 {(pick.HeroId == 0 ? "（弃权）" : _catalog.GetHero(pick.HeroId).Name)}");
                break;

            case DraftOrderPhaseEvent order:
                _orderingPhase = true;
                _myTurn = true;
                _skipBan.Visible = false;
                _skipBan.Disabled = true;
                _stepRemaining = order.TimeoutSeconds;
                AppendStatus("排序阶段：用下拉框决定出场顺序（1 号最先上场）");
                _content.Visible = false; // 排序阶段隐藏候选池/预览，避免上下挤压
                _hint.Text = "排序阶段：依次选择第 1、2、3 位出场的英雄，然后点【提交出场顺序】";
                ResetPreview();
                RebuildOrderBox();
                if (Net.Instance.IsBot)
                    _ = BotOrderAsync();
                break;

            case DraftOrderedEvent ordered:
                AppendStatus($"{SideName(ordered.Side)}已提交出场顺序");
                break;
            case DraftCompletedEvent completed:
                if (_completed) return; // 防重复事件（重放/双发）
                _completed = true;
                _stepRemaining = 0;
                _skipBan.Visible = false;
                _skipBan.Disabled = true;
                ResetPreview();
                if (completed.RosterA.Length == 0)
                {
                    AppendStatus("对局作废（有玩家未选出英雄），返回大厅……");
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(2500);
                        CallDeferred(nameof(BackToMenu));
                    });
                }
                else
                {
                    AppendStatus("禁选完成！进入战斗……");
                    Net.Instance.Roster = _mySide == "A" ? completed.RosterA : completed.RosterB;
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(1200);
                        CallDeferred(nameof(GoToBattle));
                    });
                }
                break;
        }
    }

    // ==================== 排序（原版 SortHero 下拉框式） ====================

    private void RebuildOrderBox()
    {
        foreach (var child in _orderBox.GetChildren())
            child.QueueFree();
        _orderButtons.Clear();

        if (_myPicks.Count == 0)
        {
            _orderBox.AddChild(new Label { Text = "（你未选用英雄，将自动按选用顺序）" });
            _orderBox.Visible = true;
            _confirmOrder.Visible = true;
            return;
        }

        // 出场顺序头像预览（正方形，随下方下拉框选择实时更新）
        var previewRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        previewRow.AddThemeConstantOverride("separation", 18);
        var previewSlots = new List<TextureRect>();
        for (int i = 0; i < _myPicks.Count; i++)
        {
            var portrait = new TextureRect
            {
                CustomMinimumSize = new Vector2(104, 104),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
                MouseFilter = Control.MouseFilterEnum.Stop,
            };
            previewSlots.Add(portrait);
            previewRow.AddChild(portrait);
        }
        _orderBox.AddChild(previewRow);

        for (int i = 0; i < _myPicks.Count; i++)
        {
            var row = new HBoxContainer();
            var label = new Label { Text = $"出场 {i + 1}：", CustomMinimumSize = new Vector2(70, 0) };
            var option = new OptionButton { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            foreach (var heroId in _myPicks)
                option.AddItem(_catalog.GetHero(heroId).Name);
            option.Selected = i; // 默认按选用顺序
            row.AddChild(label);
            row.AddChild(option);
            _orderBox.AddChild(row);
            _orderButtons.Add(option);
        }

        void RefreshPreview()
        {
            for (int i = 0; i < previewSlots.Count && i < _orderButtons.Count; i++)
            {
                int selected = _orderButtons[i].Selected;
                if (selected < 0 || selected >= _myPicks.Count) continue;
                int heroId = _myPicks[selected];
                string path = Net.HeroPortrait(heroId);
                previewSlots[i].Texture = ResourceLoader.Exists(path) ? GD.Load<Texture2D>(path) : null;
                previewSlots[i].TooltipText = _catalog.GetHero(heroId).Name;
            }
        }
        foreach (var option in _orderButtons)
            option.ItemSelected += _ => RefreshPreview();
        RefreshPreview();

        _orderBox.Visible = true;
        _confirmOrder.Visible = true;
        _confirmOrder.Disabled = false;
    }

    private async Task SubmitOrderAsync()
    {
        if (!_orderingPhase || _completed) return;
        var order = new List<int>();
        var used = new HashSet<int>();
        foreach (var option in _orderButtons)
        {
            var heroId = _myPicks[option.Selected];
            if (used.Contains(heroId)) continue; // 重复选择只取首次
            used.Add(heroId);
            order.Add(heroId);
        }
        if (order.Count != _myPicks.Count)
            order = _myPicks.ToList(); // 兜底：不完整时按选用顺序

        try
        {
            await Net.Instance.Lobby!.InvokeAsync("DraftOrder", Net.Instance.RoomId, Net.Instance.Token, order.ToArray());
            AppendStatus("出场顺序已提交，等待对方……");
            _confirmOrder.Disabled = true;
            foreach (var option in _orderButtons) option.Disabled = true;
        }
        catch (Exception ex)
        {
            AppendStatus($"提交失败：{ex.Message}");
        }
    }

    // ==================== 池与槽位 ====================

    private static StyleBoxFlat MakePoolCardStyle(Color bg, Color border)
    {
        return new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = border,
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 8,
            CornerRadiusTopRight = 8,
            CornerRadiusBottomRight = 8,
            CornerRadiusBottomLeft = 8,
            ContentMarginLeft = 4,
            ContentMarginTop = 4,
            ContentMarginRight = 4,
            ContentMarginBottom = 4,
        };
    }

    private static readonly StyleBoxFlat PoolCardNormal = MakePoolCardStyle(
        new Color(1f, 1f, 1f, 1f), new Color(0.95f, 0.6f, 0.72f, 1f));
    private static readonly StyleBoxFlat PoolCardHover = MakePoolCardStyle(
        new Color(1f, 0.91f, 0.93f, 1f), new Color(0.95f, 0.55f, 0.68f, 1f));
    private static readonly StyleBoxFlat PoolCardDisabled = MakePoolCardStyle(
        new Color(0.93f, 0.92f, 0.94f, 1f), new Color(0.88f, 0.82f, 0.86f, 0.8f));

    private void RebuildPool()
    {
        foreach (var child in _pool.GetChildren())
            child.QueueFree();

        foreach (var heroId in _catalog.Heroes.Keys.OrderBy(id => id))
        {
            var hero = _catalog.GetHero(heroId);
            var button = new Button
            {
                Text = hero.Name,
                Disabled = _removed.Contains(heroId) || _orderingPhase || !_myTurn,
                CustomMinimumSize = new Vector2(96, 92),
                TooltipText = BuildHeroTooltip(heroId),
            };
            string iconPath = Net.HeroSelect(heroId);
            if (ResourceLoader.Exists(iconPath))
            {
                // 有头像图标：只显示图标（属性/技能在悬停提示与右侧预览中）；限宽保证 4 列不出现横向滚动条
                button.Icon = GD.Load<Texture2D>(iconPath);
                button.Text = "";
                // 紧凑卡片内边距（4px）：4 列总宽 4×(216+8)+30=926，适配候选区且不出现横向滚动条
                button.AddThemeStyleboxOverride("normal", PoolCardNormal);
                button.AddThemeStyleboxOverride("hover", PoolCardHover);
                button.AddThemeStyleboxOverride("pressed", PoolCardHover);
                button.AddThemeStyleboxOverride("disabled", PoolCardDisabled);
                button.CustomMinimumSize = new Vector2(72, 72);
            }
            int id = heroId;
            button.Pressed += () => OnHeroButton(id);
            _pool.AddChild(button);
        }
    }

    private void RebuildSlots()
    {
        FillSlots(_enemyBanSlots, _enemyBans);
        FillSlots(_enemyPickSlots, _enemyPicks);
        FillSlots(_myBanSlots, _myBans);
        FillSlots(_myPickSlots, _myPicks);
    }

    private static void FillSlots(HBoxContainer container, List<int> heroes)
    {
        foreach (var child in container.GetChildren())
            child.QueueFree();
        foreach (var heroId in heroes)
        {
            var rect = new TextureRect
            {
                CustomMinimumSize = new Vector2(52, 52),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                TooltipText = heroId == 0 ? "弃权" : BuildHeroTooltip(heroId),
            };
            string path = heroId == 0 ? "" : Net.HeroSelect(heroId);
            if (ResourceLoader.Exists(path))
                rect.Texture = GD.Load<Texture2D>(path);
            else
                rect.AddChild(new Label { Text = heroId == 0 ? "弃权" : $"{heroId}", HorizontalAlignment = HorizontalAlignment.Center });
            container.AddChild(rect);
        }
    }

    private void OnHeroButton(int heroId)
    {
        if (_orderingPhase || !_myTurn || _completed || _acting) return;
        _selectedHeroId = heroId;
        ShowPreview(heroId);
        _confirmHero.Disabled = _currentKind == "";
    }

    private void OnConfirmHero()
    {
        if (_selectedHeroId <= 0 || _orderingPhase || !_myTurn || _completed || _acting) return;
        int heroId = _selectedHeroId;
        _selectedHeroId = 0;
        _acting = true;
        _confirmHero.Disabled = true;
        _skipBan.Disabled = true;
        _ = ActAsync(_currentKind, heroId);
    }

    /// <summary>快速跳过本次禁用（表示不禁）：仅在己方禁用回合可用，每次禁用只允许跳过 1 次。</summary>
    private void OnSkipBanPressed()
    {
        if (_currentKind != "ban" || _orderingPhase || !_myTurn || _completed || _acting || _skipUsedThisTurn)
            return;
        _skipUsedThisTurn = true;
        _acting = true;
        _skipBan.Disabled = true;
        _confirmHero.Disabled = true;
        ResetPreview();
        AppendStatus("已跳过本次禁用（不禁英雄）");
        _ = ActAsync("ban", 0);
    }

    /// <summary>清空预览与选择（轮次切换、进入排序/结束时调用）。</summary>
    private void ResetPreview()
    {
        _selectedHeroId = 0;
        _previewName.Text = "英雄预览";
        _previewPortrait.Texture = null;
        _previewStats.Text = "点击左侧候选英雄查看大图、属性与技能。";
        _previewSkills.Text = "";
        _confirmHero.Disabled = true;
    }

    /// <summary>右侧预览：英雄大图 + 属性 + 四技能说明。</summary>
    private void ShowPreview(int heroId)
    {
        var hero = _catalog.GetHero(heroId);
        string portrait = Net.HeroPortrait(heroId);
        _previewPortrait.Texture = ResourceLoader.Exists(portrait) ? GD.Load<Texture2D>(portrait) : null;
        _previewName.Text = $"{hero.Name}（{hero.Ename}）";
        _previewStats.Text =
            $"生命 {hero.Hp} ｜ 魔法 {hero.Mp} ｜ 攻击 {hero.Atk}\n" +
            $"护甲 {hero.Def} ｜ 魔抗 {hero.Adf} ｜ 行动力 {hero.Move} ｜ 回蓝 {hero.Remp}" +
            (hero.Crystal ? "\n✨ 可激活结晶之力" : "");

        var skills = new System.Text.StringBuilder();
        foreach (var slot in new[] { SkillSlot.Q, SkillSlot.W, SkillSlot.E, SkillSlot.R })
        {
            var skill = _catalog.GetSkill(hero, slot);
            if (skill is null) continue;
            skills.AppendLine($"[b][color=#c23a63][{slot}] {skill.Name}[/color][/b]（{skill.Mp} 蓝）");
            skills.AppendLine(skill.Describe);
            skills.AppendLine();
        }
        _previewSkills.Text = skills.ToString();
    }

    private async Task ActAsync(string kind, int heroId)
    {
        try
        {
            if (kind == "ban")
                await Net.Instance.Lobby!.InvokeAsync("DraftBan", Net.Instance.RoomId, Net.Instance.Token, heroId);
            else
                await Net.Instance.Lobby!.InvokeAsync("DraftPick", Net.Instance.RoomId, Net.Instance.Token, heroId);
            _myTurn = false;
            _confirmHero.Disabled = true;
            _skipBan.Disabled = true;
            _skipBan.Visible = false;
        }
        catch (Exception ex)
        {
            AppendStatus($"操作被拒绝：{ex.Message}");
            // 请求被拒且仍轮到己方禁用时，恢复跳过按钮以便重试（本回合尚未成功跳过）
            if (_myTurn && _currentKind == "ban" && !_completed)
            {
                _skipUsedThisTurn = false;
                _skipBan.Visible = true;
                _skipBan.Disabled = false;
            }
        }
        finally
        {
            _acting = false;
        }
    }

    private async Task BotActAsync(string kind)
    {
        await Task.Delay(300);
        if (_completed) return;
        var available = _catalog.Heroes.Keys.Where(id => !_removed.Contains(id)).ToArray();
        int heroId = available.Length > 0 ? available[0] : 0;
        await ActAsync(kind, heroId);
    }

    private async Task BotOrderAsync()
    {
        await Task.Delay(300);
        await SubmitOrderAsync();
    }

    private static string BuildHeroTooltip(int heroId)
    {
        var catalog = GameDataCatalog.LoadDefault();
        var hero = catalog.GetHero(heroId);
        var parts = new List<string>
        {
            $"{hero.Name}（{hero.Ename}）",
            $"生命 {hero.Hp}  魔法 {hero.Mp}",
            $"攻击 {hero.Atk}  护甲 {hero.Def}  魔抗 {hero.Adf}",
            $"行动力 {hero.Move}  回蓝 {hero.Remp}",
            "技能：",
        };
        foreach (var slot in new[] { SkillSlot.Q, SkillSlot.W, SkillSlot.E, SkillSlot.R })
        {
            var skill = catalog.GetSkill(hero, slot);
            if (skill is not null)
                parts.Add($"  [{slot}] {skill.Name}（{skill.Mp} 蓝）：{skill.Describe.Replace('\n', ' ')}");
        }
        return UiHelpers.Wrap(string.Join("\n", parts));
    }

    private void GoToBattle() => GetTree().ChangeSceneToFile("res://scenes/Battle.tscn");
    private void BackToMenu() => GetTree().ChangeSceneToFile("res://scenes/MainMenu.tscn");

    private string SideName(string side) => side == _mySide ? "我方" : "对方";

    private void AppendStatus(string text)
    {
        _status.Text = text;
        if (Net.Instance.IsBot)
            GD.Print($"[bot][draft:{_mySide}] {text}");
    }
}
