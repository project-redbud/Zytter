using Godot;

namespace Zytter.Client;

/// <summary>
/// 比赛结算界面（复刻原版 BalanceGame）：
/// 标题「比赛胜利/失败」+ 对阵面板（玩家/PICK/BAN/击杀/死亡/平均伤害/Rating/Elo±）
/// + 右侧个人结算摘要（Rating↑↓、Elo 变化、Rank / 定级赛剩余）+ 返回主菜单。
/// </summary>
public partial class SettlementWindow : Window
{
    public Guid RoomId { get; set; }
    public string Token { get; set; } = "";
    public string MySide { get; set; } = "A";

    /// <summary>战斗界面传入的完整对局日志文本（「导出日志」写入 zytter-{时间}.txt）。</summary>
    public string ExportLogText { get; set; } = "";

    /// <summary>调试/截图用：直接指定房间号与视角（正常流程由 Battle 设置 RoomId/Token/MySide）。</summary>
    [Export] public string DebugRoomId { get; set; } = "";
    [Export] public string DebugMySide { get; set; } = "";

    private Label _title = null!;
    private Control _viewHost = null!;
    private Label _summaryRating = null!;
    private Label _summaryElo = null!;
    private Label _summaryRank = null!;
    private Label _summaryRound = null!;
    private Label _summaryReason = null!;
    private Label _summaryTime = null!;
    private Label _status = null!;

    public override void _Ready()
    {
        _title = GetNode<Label>("%Title");
        _viewHost = GetNode<Control>("%ViewHost");
        _summaryRating = GetNode<Label>("%SummaryRating");
        _summaryElo = GetNode<Label>("%SummaryElo");
        _summaryRank = GetNode<Label>("%SummaryRank");
        _summaryRound = GetNode<Label>("%SummaryRound");
        _summaryReason = GetNode<Label>("%SummaryReason");
        _summaryTime = GetNode<Label>("%SummaryTime");
        _status = GetNode<Label>("%Status");
        GetNode<Button>("%Back").Pressed += () => GetTree().ChangeSceneToFile("res://scenes/MainMenu.tscn");
        GetNode<Button>("%ExportLog").Pressed += OnExportLogPressed;
        if (RoomId == Guid.Empty && Guid.TryParse(DebugRoomId, out var debugRoom))
            RoomId = debugRoom;
        if (string.IsNullOrEmpty(Token)) Token = Net.Instance.Token;
        if (string.IsNullOrEmpty(MySide) || MySide == "A" && !string.IsNullOrEmpty(DebugMySide)) MySide = DebugMySide;
        if (string.IsNullOrEmpty(MySide)) MySide = Net.Instance.Side;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        _status.Text = "正在读取结算数据……";
        var record = await MatchRecordsApi.FetchByRoomAsync(RoomId, Token);
        if (!IsInstanceValid(this) || IsQueuedForDeletion()) return;
        if (record is null)
        {
            _title.Text = "结算数据读取失败";
            _status.Text = "服务器未返回本场结算，请返回主菜单查看历史战绩。";
            return;
        }

        var myId = MySide == "A" ? record.P1Id : record.P2Id;
        bool p1 = record.IsP1(myId);
        bool win = record.WinnerId is not null && record.WinnerId == myId;

        _title.Text = win ? "比赛胜利" : (record.WinnerId is null ? "平局" : "比赛失败");
        _title.AddThemeColorOverride("font_color", win ? new Color(0.9f, 0.35f, 0.5f, 1f) : new Color(0.55f, 0.42f, 0.58f, 1f));

        foreach (var child in _viewHost.GetChildren())
            child.QueueFree();
        _viewHost.AddChild(MatchView.Build(record));

        double matchRating = record.MyRating(p1);
        double ratingAfter = record.MyRatingAfter(p1);
        _summaryRating.Text = $"Rating：{MatchRecordsApi.Fmt(matchRating)} {(matchRating >= ratingAfter ? "↑" : "↓")}";

        int preElo = record.MyElo(p1);
        int delta = record.MyEloDelta(p1);
        int placements = record.MyPlacements(p1);
        int newElo = Math.Max(0, preElo + delta);
        if (placements > 0)
        {
            _summaryElo.Text = "Elo：定级赛";
            _summaryRank.Text = $"定级赛：还需胜利 {placements} 局激活";
            _summaryRank.TooltipText = $"再获得 {placements} 局天梯匹配的胜利以激活段位评价";
        }
        else
        {
            _summaryElo.Text = $"Elo：{newElo}（{MatchRecordsApi.Signed(delta)}）";
            _summaryRank.Text = $"Rank：{MatchRecordsApi.RankFor(newElo, placements)}";
            _summaryRank.TooltipText = "";
        }

        _summaryRound.Text = $"回合数：第 {record.Rounds} 回合";
        _summaryReason.Text = $"胜负原因：{MatchRecordsApi.ReasonText(record.Reason)}";
        _summaryTime.Text = $"时间：{MatchRecordsApi.FormatTime(record.CreatedAt)}";
        _status.Text = $"编号 #{record.Id}";
    }

    /// <summary>结算界面「导出日志」：写出 zytter-{时间}.txt 并在状态栏显示保存路径。</summary>
    private void OnExportLogPressed()
    {
        string content = string.IsNullOrWhiteSpace(ExportLogText)
            ? "学园激斗事件簿（Zytter）· 对局日志\n（本次对局没有可导出的详细日志）"
            : ExportLogText;
        if (MatchLogExport.TryExport(content, out string path, out string error))
            _status.Text = string.IsNullOrEmpty(error)
                ? $"日志已导出：{path}"
                : $"日志已导出：{path}（{error}）";
        else
            _status.Text = $"导出失败：{error}";
    }
}
