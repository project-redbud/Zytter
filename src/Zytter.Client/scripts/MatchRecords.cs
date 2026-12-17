using System.Net.Http.Json;

namespace Zytter.Client;

/// <summary>服务器结算/历史战绩记录 DTO（与服务端 MatchRecordDto camelCase 一致）。</summary>
public sealed class MatchRecordDto
{
    public long Id { get; set; }
    public DateTime CreatedAt { get; set; }
    public Guid RoomId { get; set; }
    public string Reason { get; set; } = "";
    public int Rounds { get; set; }
    public long? P1Id { get; set; }
    public string P1Name { get; set; } = "";
    public long? P2Id { get; set; }
    public string P2Name { get; set; } = "";
    public long? WinnerId { get; set; }
    public int P1Elo { get; set; }
    public int P2Elo { get; set; }
    public int P1EloDelta { get; set; }
    public int P2EloDelta { get; set; }
    public double P1Rating { get; set; }
    public double P2Rating { get; set; }
    public double P1RatingAfter { get; set; }
    public double P2RatingAfter { get; set; }
    public int P1Kills { get; set; }
    public int P1Deaths { get; set; }
    public int P2Kills { get; set; }
    public int P2Deaths { get; set; }
    public double P1Adr { get; set; }
    public double P2Adr { get; set; }
    public int P1Placements { get; set; }
    public int P2Placements { get; set; }
    public int[] P1Picks { get; set; } = Array.Empty<int>();
    public int[] P2Picks { get; set; } = Array.Empty<int>();
    public int[] P1Bans { get; set; } = Array.Empty<int>();
    public int[] P2Bans { get; set; } = Array.Empty<int>();
    public string ServerName { get; set; } = "";
    public string HostIp { get; set; } = "";
}

/// <summary>战绩接口客户端：/records/mine 与 /records/room/{roomId}。</summary>
public static class MatchRecordsApi
{
    private static HttpClient CreateClient() => new()
    {
        BaseAddress = new Uri(Net.Instance.ServerUrl),
        Timeout = TimeSpan.FromSeconds(5),
    };

    public static async Task<List<MatchRecordDto>> FetchMineAsync(string token)
    {
        using var http = CreateClient();
        return await http.GetFromJsonAsync<List<MatchRecordDto>>(
                   $"/records/mine?token={Uri.EscapeDataString(token)}") ?? new List<MatchRecordDto>();
    }

    /// <summary>结算记录可能在 BattleEnded 广播后数百毫秒才落库，轮询等待。</summary>
    public static async Task<MatchRecordDto?> FetchByRoomAsync(Guid roomId, string token, int attempts = 20, int delayMs = 250)
    {
        using var http = CreateClient();
        for (int i = 0; i < attempts; i++)
        {
            try
            {
                var record = await http.GetFromJsonAsync<MatchRecordDto>(
                    $"/records/room/{roomId}?token={Uri.EscapeDataString(token)}");
                if (record is not null)
                    return record;
            }
            catch
            {
                // 404/网络瞬断：继续重试
            }
            await Task.Delay(delayMs);
        }
        return null;
    }

    /// <summary>按视角（A=玩家1 / B=玩家2）取当前玩家的积分字段。</summary>
    public static bool IsP1(this MatchRecordDto r, long? myId) => myId is not null && r.P1Id == myId;
    public static int MyElo(this MatchRecordDto r, bool p1) => p1 ? r.P1Elo : r.P2Elo;
    public static int MyEloDelta(this MatchRecordDto r, bool p1) => p1 ? r.P1EloDelta : r.P2EloDelta;
    public static double MyRating(this MatchRecordDto r, bool p1) => p1 ? r.P1Rating : r.P2Rating;
    public static double MyRatingAfter(this MatchRecordDto r, bool p1) => p1 ? r.P1RatingAfter : r.P2RatingAfter;
    public static int MyPlacements(this MatchRecordDto r, bool p1) => p1 ? r.P1Placements : r.P2Placements;

    public static string Signed(int value) => value >= 0 ? $"+{value}" : value.ToString();
    public static string Fmt(double value) => value.ToString("0.##");

    public static string ReasonText(string reason) => reason switch
    {
        "Annihilation" => "全灭",
        "RoundExhausted" => "回合耗尽判定",
        "Surrender" => "投降",
        "Disconnect" => "掉线",
        _ => reason,
    };

    /// <summary>服务器时间为 UTC（可能不带 Kind），统一转本地时间展示。</summary>
    public static string FormatTime(DateTime time)
    {
        DateTime utc = time.Kind == DateTimeKind.Utc
            ? time
            : DateTime.SpecifyKind(time, DateTimeKind.Utc);
        return utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    }

    /// <summary>段位阈值（与服务端 SeasonCalculator / 原版 getRank 一致）。</summary>
    public static string RankFor(int elo, int placementsLeft)
    {
        if (placementsLeft > 0) return "未定级";
        return elo switch
        {
            >= 2600 => "S",
            >= 2200 => "A+",
            >= 1800 => "A",
            >= 1400 => "B",
            >= 1000 => "C",
            >= 600 => "D",
            _ => "E",
        };
    }
}
