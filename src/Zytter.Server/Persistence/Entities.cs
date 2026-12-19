namespace Zytter.Server.Persistence;

/// <summary>玩家账户。密码使用 PBKDF2 加盐哈希（旧版明文存储，重构时修复）。</summary>
public sealed class Account
{
    public long Id { get; set; }
    public required string Username { get; set; }
    public required string PasswordHash { get; set; }
    public int Elo { get; set; } = 1200;
    public int RatingGames { get; set; }
    public int Wins { get; set; }
    public int Losses { get; set; }
    public int BestElo { get; set; } = 1200;

    /// <summary>技术评分（原版 Rating：场均 造成伤害/承受伤害，保留两位）。</summary>
    public double Rating { get; set; }

    /// <summary>历史最佳技术评分。</summary>
    public double BestRating { get; set; }

    /// <summary>历史最佳段位（原版 bestrank，按段位权重只升不降）。</summary>
    public string BestRank { get; set; } = "未定级";

    /// <summary>剩余定级赛场数（新账号 5；每赢一场 -1；归零后激活段位）。</summary>
    public int PlacementsLeft { get; set; } = 5;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>英雄养成状态（等级/经验等，MVP 阶段先占位）。</summary>
public sealed class HeroOwnership
{
    public required long AccountId { get; set; }
    public required int HeroId { get; set; }
    public int Level { get; set; } = 1;
    public int Experience { get; set; }
    public int Wins { get; set; }
    public int Plays { get; set; }
}

/// <summary>对局记录。</summary>
public sealed class MatchRecord
{
    public long Id { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public long? WinnerAccountId { get; set; }
    public long? LoserAccountId { get; set; }
    public int Rounds { get; set; }
    public int WinnerKills { get; set; }
    public int LoserKills { get; set; }
    public required string Reason { get; set; } // 胜负原因（Annihilation/RoundExhausted/Surrender/Disconnect）

    // ===== 复刻原版 games 表的完整结算/历史战绩字段 =====
    public Guid RoomId { get; set; }
    public long? PlayerAAccountId { get; set; }
    public long? PlayerBAccountId { get; set; }
    public string PlayerAName { get; set; } = "";
    public string PlayerBName { get; set; } = "";
    public int EloA { get; set; }
    public int EloB { get; set; }
    public int EloDeltaA { get; set; }
    public int EloDeltaB { get; set; }
    public double RatingA { get; set; }
    public double RatingB { get; set; }
    public double RatingAfterA { get; set; }
    public double RatingAfterB { get; set; }
    public int KillsA { get; set; }
    public int KillsB { get; set; }
    public int DeathsA { get; set; }
    public int DeathsB { get; set; }
    public double AdrA { get; set; }
    public double AdrB { get; set; }
    public int PlacementsLeftA { get; set; }
    public int PlacementsLeftB { get; set; }
    public string PicksA { get; set; } = "";
    public string PicksB { get; set; } = "";
    public string BansA { get; set; } = "";
    public string BansB { get; set; } = "";
    public string ServerName { get; set; } = "";
    public string HostIp { get; set; } = "";
}

/// <summary>
/// 站点展示配置（单行表 Id=1）。首页大标题 / 赛季排行标题 / 赛季名称 / 赛季起止日期
/// 均可在数据库中直接修改，/info 每次请求实时读取，无需重启或重新发版。
/// </summary>
public sealed class SiteConfig
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;

    /// <summary>首页（主界面）大标题，例如 "[S1] 启程赛季"。</summary>
    public string HomeTitle { get; set; } = "[S1] 启程赛季";

    /// <summary>赛季排名（赛季数据窗）标题，例如 "学园激斗事件簿"。</summary>
    public string BoardTitle { get; set; } = "学园激斗事件簿";

    /// <summary>赛季名称，例如 "启程赛季"。</summary>
    public string SeasonName { get; set; } = "启程赛季";

    /// <summary>赛季开始日期（UTC 日期，展示为 YYYY年M月D日）。</summary>
    public DateOnly SeasonStart { get; set; } = new(2026, 12, 1);

    /// <summary>赛季结束日期（UTC 日期，展示为 YYYY年M月D日）。</summary>
    public DateOnly SeasonEnd { get; set; } = new(2027, 11, 30);
}

/// <summary>
/// 英雄统计（复刻原版 herorating）：Play=计入统计的对局场数（每局所有英雄同步 +1，是 BP 率的分母），
/// Ban/Pick=双方禁用/选用条目累计次数，Win=选用方获胜的累计次数。
/// 胜率等比率不落库，由 /heroes/stats 按原版公式实时计算：
/// banRate = ban/play、pickRate = pick/play、winRate = win/pick（保留 2 位小数）。
/// </summary>
public sealed class HeroRating
{
    public int HeroId { get; set; }
    public int Play { get; set; }
    public int Ban { get; set; }
    public int Pick { get; set; }
    public int Win { get; set; }
}
