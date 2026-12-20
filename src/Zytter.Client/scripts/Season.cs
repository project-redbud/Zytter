using System.Net.Http.Json;
using System.Text.Json;
using Godot;

namespace Zytter.Client;

/// <summary>
/// 赛季数据（复刻原版 Season.java 双栏布局）：左侧赛季天梯排行榜 + 统计时间，
/// 右侧 [版本] 服务器名 / 赛季时间 / 当前赛季数据（Elo/Rank/定级 + 场次胜败胜率）。
/// 以模态窗（Window）形式由主界面弹出，关闭即释放，不切换场景。
/// </summary>
public partial class Season : Window
{
    private Tree _board = null!;
    private Label _updatedAt = null!;
    private Label _serverTag = null!;
    private Label _seasonTime = null!;
    private Label _username = null!;
    private Label _eloRow = null!;
    private Label _rankRow = null!;
    private Label _ratingRow = null!;
    private Label _gamesRow = null!;
    private Label _winRow = null!;
    private Label _loseRow = null!;
    private Label _rateRow = null!;
    private Label _status = null!;

    public override void _Ready()
    {
        _board = GetNode<Tree>("%Board");
        _updatedAt = GetNode<Label>("%UpdatedAt");
        _serverTag = GetNode<Label>("%ServerTag");
        _seasonTime = GetNode<Label>("%SeasonTime");
        _username = GetNode<Label>("%Username");
        _eloRow = GetNode<Label>("%EloRow");
        _rankRow = GetNode<Label>("%RankRow");
        _ratingRow = GetNode<Label>("%RatingRow");
        _gamesRow = GetNode<Label>("%GamesRow");
        _winRow = GetNode<Label>("%WinRow");
        _loseRow = GetNode<Label>("%LoseRow");
        _rateRow = GetNode<Label>("%RateRow");
        _status = GetNode<Label>("%Status");
        _status.Visible = false; // 空状态栏不占高度，避免底部大片空白
        // 关闭模态窗：发射 close_requested，由主界面负责释放（Esc/标题栏 X 也走同一路径）
        GetNode<Button>("%Back").Pressed += () => EmitSignal(SignalName.CloseRequested);
        GetNode<Button>("%History").Pressed += OpenRecords;
        _ = LoadAsync();
    }

    /// <summary>打开历史战绩窗口（原版 Season → Records）；隐藏赛季窗，战绩关闭后恢复显示。</summary>
    private void OpenRecords()
    {
        if (GetParent()?.GetNodeOrNull<Window>("RecordsWindow") is not null)
            return;
        var scene = ResourceLoader.Load<PackedScene>("res://scenes/Records.tscn");
        if (scene?.Instantiate() is not Window records)
            return;
        records.Name = "RecordsWindow";
        records.Exclusive = true;
        records.CloseRequested += records.QueueFree;
        records.TreeExited += () =>
        {
            if (IsInstanceValid(this))
                Visible = true;
        };
        Visible = false;
        (GetParent() ?? (Node)GetTree().Root).AddChild(records);
        records.PopupCentered();
    }

    private async Task LoadAsync()
    {
        _status.Text = "正在加载赛季数据……";
        _status.Visible = true;
        try
        {
            using var http = new System.Net.Http.HttpClient { BaseAddress = new Uri(Net.Instance.ServerUrl) };

            var boardTask = http.GetFromJsonAsync<JsonElement>("/season/top");
            var meTask = http.GetFromJsonAsync<JsonElement>($"/season/me?token={Uri.EscapeDataString(Net.Instance.Token)}");
            var infoTask = http.GetFromJsonAsync<JsonElement>("/info");
            await Task.WhenAll(boardTask, meTask, infoTask);

            // 窗体可能已被用户关闭，避免对已释放节点赋值
            if (IsQueuedForDeletion()) return;

            var board = await boardTask;
            var me = await meTask;
            var info = await infoTask;

            // 赛季排行标题固定（数据库 boardTitle，如「学园激斗事件簿」）；赛季时间 = 赛季名称 · 起止日期
            string boardTitle = info.TryGetProperty("boardTitle", out var bt) ? bt.GetString() ?? "" : "";
            _serverTag.Text = boardTitle.Length > 0
                ? boardTitle
                : $"[{info.GetProperty("version").GetString()}] {info.GetProperty("name").GetString()}";
            string seasonTime = info.TryGetProperty("seasonTime", out var st) ? st.GetString() ?? "" : "";
            string seasonName = info.TryGetProperty("seasonName", out var sn) ? sn.GetString() ?? "" : "";
            _seasonTime.Text = seasonName.Length > 0
                ? $"赛季时间：{seasonName} · {seasonTime}"
                : $"赛季时间：{seasonTime}";
            _updatedAt.Text = $"数据统计截至于：{DateTime.Now:yyyy-MM-dd HH:mm:ss}";

            // 左侧排行榜：表格（Tree 六列 + 列头）
            _board.Columns = 6;
            _board.HideRoot = true;
            _board.ColumnTitlesVisible = true;
            _board.SetColumnTitle(0, "排名");
            _board.SetColumnTitle(1, "玩家");
            _board.SetColumnTitle(2, "Elo");
            _board.SetColumnTitle(3, "段位");
            _board.SetColumnTitle(4, "场次");
            _board.SetColumnTitle(5, "胜率");
            for (int col = 0; col < 6; col++)
                _board.SetColumnTitleAlignment(col, HorizontalAlignment.Center);
            _board.SetColumnCustomMinimumWidth(0, 76);
            _board.SetColumnCustomMinimumWidth(2, 78);
            _board.SetColumnCustomMinimumWidth(3, 94);
            _board.SetColumnCustomMinimumWidth(4, 56);
            _board.SetColumnCustomMinimumWidth(5, 66);
            _board.SetColumnExpand(1, true);
            _board.Clear();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            // 必须显式建一个隐藏根项再把数据行挂为子项；否则首行会被当成根项隐藏（原 TOP1 消失的原因）
            var rootItem = _board.GetRoot();
            if (rootItem is null)
            {
                _board.CreateItem();
                rootItem = _board.GetRoot();
            }

            void AddRows(string prefix)
            {
                var source = prefix == "top" ? board.GetProperty("top") : board.GetProperty("reserve");
                foreach (var row in source.EnumerateArray())
                {
                    var item = _board.CreateItem(rootItem);
                    item.SetText(0, row.GetProperty("position").GetString());
                    item.SetText(1, row.GetProperty("username").GetString());
                    // 定级赛玩家不展示 Elo 数值，显示「定级赛」
                    string eloText = row.TryGetProperty("eloText", out var et)
                        ? et.GetString() ?? "定级赛"
                        : (row.TryGetProperty("placed", out var placed) && !placed.GetBoolean()
                            ? "定级赛"
                            : row.GetProperty("elo").GetInt32().ToString());
                    item.SetText(2, eloText);
                    item.SetText(3, row.GetProperty("rank").GetString());
                    item.SetText(4, row.GetProperty("games").GetInt32().ToString());
                    item.SetText(5, $"{row.GetProperty("winRate").GetDouble()}%");
                    // 表格内容全部居中对齐
                    for (int col = 0; col < 6; col++)
                        item.SetTextAlignment(col, HorizontalAlignment.Center);
                }
            }
            AddRows("top");
            AddRows("reserve");

            // 右侧当前赛季数据
            int elo = me.GetProperty("elo").GetInt32();
            int best = me.GetProperty("bestElo").GetInt32();
            int placements = me.GetProperty("placementsLeft").GetInt32();
            int wins = me.GetProperty("wins").GetInt32();
            int losses = me.GetProperty("losses").GetInt32();
            int games = wins + losses;
            double winRate = me.GetProperty("winRate").GetDouble();
            double rating = me.TryGetProperty("rating", out var ratingProp) ? ratingProp.GetDouble() : 0;
            double bestRating = me.TryGetProperty("bestRating", out var bestRatingProp) ? bestRatingProp.GetDouble() : 0;
            var inv = System.Globalization.CultureInfo.InvariantCulture;

            _username.Text = me.GetProperty("username").GetString() ?? "";
            _eloRow.Text = placements > 0 ? "Elo：定级赛" : $"Elo：{elo}（Best：{best}）";
            // 定级赛提示以括号跟在 Rank 后，仅未定级时显示（需累计胜利 X 局激活）
            _rankRow.Text = placements > 0
                ? $"Rank：未定级（还需胜利 {placements} 局激活）"
                : $"Rank：{me.GetProperty("rank").GetString()}";
            _ratingRow.Text = games > 0
                ? $"Rating：{rating.ToString("0.00", inv)}（Best：{bestRating.ToString("0.00", inv)}）"
                : "Rating：0（Best：0）";
            _gamesRow.Text = $"赛季场次：{games}";
            _winRow.Text = $"赛季胜场：{wins}";
            _loseRow.Text = $"赛季败场：{losses}";
            _rateRow.Text = $"赛季胜率：{winRate}%";

            _status.Text = "";
            _status.Visible = false;
        }
        catch (Exception ex)
        {
            _status.Text = $"加载失败：{ex.Message}";
            _status.Visible = true;
        }
    }
}
