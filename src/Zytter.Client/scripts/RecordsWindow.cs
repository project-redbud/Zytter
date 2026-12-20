using Godot;

namespace Zytter.Client;

/// <summary>
/// 历史战绩界面（复刻原版 Records）：
/// 左侧列表（编号 / 胜负 / 积分变动，定级赛显示「定级赛」），
/// 选中一行 → 右侧复刻 BalanceGame 的对阵详情（玩家[W]/[L]、PICK/BAN、击杀/死亡/ADR/Rating/Elo±），
/// 底部显示服务器/时间与「本场比赛 Rating」「elo 变动 old（±d）→ new」摘要。
/// </summary>
public partial class RecordsWindow : Window
{
    private Tree _list = null!;
    private VBoxContainer _host = null!;
    private Label _hint = null!;
    private Label _summaryRating = null!;
    private Label _summaryElo = null!;
    private Label _gameInfo = null!;
    private readonly List<MatchRecordDto> _records = new();
    private static readonly Color WinRowBg = new(0.86f, 0.95f, 0.86f, 1f);   // 胜：浅绿
    private static readonly Color LoseRowBg = new(0.99f, 0.87f, 0.88f, 1f);  // 负：浅红

    public override void _Ready()
    {
        _list = GetNode<Tree>("%List");
        _host = GetNode<VBoxContainer>("%DetailHost");
        _hint = GetNode<Label>("%Hint");
        _summaryRating = GetNode<Label>("%SummaryRating");
        _summaryElo = GetNode<Label>("%SummaryElo");
        _gameInfo = GetNode<Label>("%GameInfo");
        GetNode<Button>("%Back").Pressed += () => EmitSignal(SignalName.CloseRequested);

        _list.Columns = 3;
        _list.HideRoot = true;
        _list.ColumnTitlesVisible = true;
        _list.SetColumnTitle(0, "编号");
        _list.SetColumnTitle(1, "胜负");
        _list.SetColumnTitle(2, "+/-");
        for (int col = 0; col < 3; col++)
            _list.SetColumnTitleAlignment(col, HorizontalAlignment.Center);
        _list.SetColumnExpand(0, false);
        _list.SetColumnExpand(1, false);
        _list.SetColumnExpand(2, true);
        _list.SetColumnCustomMinimumWidth(0, 76);
        _list.SetColumnCustomMinimumWidth(1, 64);
        _list.ItemSelected += ShowSelected;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        _hint.Text = "读取中，请稍后......";
        try
        {
            var records = await MatchRecordsApi.FetchMineAsync(Net.Instance.Token);
            if (!IsInstanceValid(this) || IsQueuedForDeletion()) return;
            _records.Clear();
            _records.AddRange(records);

            _list.Clear();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

            if (_records.Count == 0)
            {
                _hint.Text = "没有查询到您的任何一场比赛记录。";
                _hint.Visible = true;
                return;
            }

            for (int i = 0; i < _records.Count; i++)
            {
                var r = _records[i];
                bool p1 = IsPerspectiveP1(r);
                var myId = p1 ? r.P1Id : r.P2Id;
                bool win = r.WinnerId is not null && r.WinnerId == myId;
                string result = r.WinnerId is null ? "平局" : (win ? "胜" : "负");
                int placements = r.MyPlacements(p1);
                string delta = placements > 0 ? "定级赛" : MatchRecordsApi.Signed(r.MyEloDelta(p1));

                var rootItem = _list.GetRoot();
                if (rootItem is null)
                {
                    _list.CreateItem(null);
                    rootItem = _list.GetRoot();
                }
                var item = _list.CreateItem(rootItem);
                item.SetText(0, r.Id.ToString());
                item.SetText(1, result);
                item.SetText(2, delta);
                item.SetMetadata(0, i);
                // 表格内容居中对齐
                for (int col = 0; col < 3; col++)
                    item.SetTextAlignment(col, HorizontalAlignment.Center);
                // 胜场行浅绿底、负场行浅红底（平局保持默认）
                if (r.WinnerId is not null)
                {
                    Color rowBg = win ? WinRowBg : LoseRowBg;
                    for (int col = 0; col < 3; col++)
                        item.SetCustomBgColor(col, rowBg, false);
                }
            }
            _hint.Text = "请从左边的列表中选择一场比赛来查看详细信息。";
            _hint.Visible = true;
        }
        catch (Exception ex)
        {
            _hint.Text = $"读取历史战绩失败：{ex.Message}";
            _hint.Visible = true;
        }
    }

    private bool IsPerspectiveP1(MatchRecordDto r)
    {
        string me = Net.Instance.Username;
        if (r.P1Name == me && r.P2Name != me) return true;
        if (r.P2Name == me && r.P1Name != me) return false;
        return true;
    }

    private void ShowSelected()
    {
        var selected = _list.GetSelected();
        if (selected is null) return;
        int index = selected.GetMetadata(0).AsInt32();
        if (index < 0 || index >= _records.Count) return;
        var r = _records[index];

        _hint.Visible = false;
        foreach (var child in _host.GetChildren())
            child.QueueFree();
        _host.AddChild(MatchView.Build(r));

        bool p1 = IsPerspectiveP1(r);
        double matchRating = r.MyRating(p1);
        _summaryRating.Text = $"本场比赛Rating：{MatchRecordsApi.Fmt(matchRating)}";

        int placements = r.MyPlacements(p1);
        if (placements == 0)
        {
            int preElo = r.MyElo(p1);
            int delta = r.MyEloDelta(p1);
            _summaryElo.Text = $"本场比赛elo变动：{preElo}（{MatchRecordsApi.Signed(delta)}）→ {preElo + delta}";
        }
        else
        {
            _summaryElo.Text = "本场比赛为定级赛（累计胜利 5 局激活段位），天梯积分已隐藏。";
        }
        _gameInfo.Text = $"{Net.Instance.Username} - {r.ServerName} - {r.HostIp} - {MatchRecordsApi.FormatTime(r.CreatedAt)}";
    }
}
