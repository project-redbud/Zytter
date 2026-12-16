using Microsoft.EntityFrameworkCore;
using Zytter.Core.Battle;
using Zytter.Server.Features.Season;
using Zytter.Server.Persistence;

namespace Zytter.Server.Features.Battle;

/// <summary>
/// 对局结算落库：对局结束瞬间（房间终局后的首个节拍）结算一次（房间级幂等）。
/// 复刻原版 Fight.getElo() 结算表：
/// - Rating = 累计造成伤害 / 累计承受伤害（保留 2 位，&gt;3 时取 2.80 + 0.02×随机0~9）
/// - Elo 变动按 定级赛 / 分差≤800 / 分差&gt;800 / 高低分方 多档计算
/// - 胜利方定级赛剩余场次 -1；Rating 累计按原版公式；Best 只升不降
/// - 写入完整 MatchRecord 供结算界面与历史战绩界面展示
/// </summary>
public sealed class MatchRecorder
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly ILogger<MatchRecorder> _logger;
    private readonly string _serverName;
    private readonly string _hostIp;

    public MatchRecorder(IDbContextFactory<AppDbContext> dbFactory, ILogger<MatchRecorder> logger, IConfiguration configuration)
    {
        _dbFactory = dbFactory;
        _logger = logger;
        _serverName = configuration["Server:Name"] ?? "红芽计划 · 学园激斗事件簿";
        _hostIp = configuration["Urls"] ?? "http://0.0.0.0:17717";
    }

    /// <summary>结算一次对局（幂等：房间级原子标记防止重复写入与重复加减分）。</summary>
    public async Task RecordAsync(BattleRoom room)
    {
        if (room.IsAi) return;
        if (Interlocked.CompareExchange(ref room.SettledFlag, 1, 0) != 0)
            return;

        (BattleSide? Winner, VictoryReason? Reason, int Rounds, int KillsA, int DeathsA, int KillsB, int DeathsB, double DealtA, double TakenA, double DealtB, double TakenB) snap = default;
        room.WithSession(s =>
        {
            snap = (
                s.Winner,
                s.WinReason,
                s.Round,
                s.PlayerA.Kills,
                s.PlayerA.Deaths,
                s.PlayerB.Kills,
                s.PlayerB.Deaths,
                s.PlayerA.TotalDamageDealt,
                s.PlayerA.TotalDamageTaken,
                s.PlayerB.TotalDamageDealt,
                s.PlayerB.TotalDamageTaken);
        });

        if (snap.Winner is null || snap.Reason is null)
        {
            _logger.LogInformation("房间 {RoomId} 无胜负结果，跳过结算", room.Id);
            return;
        }

        long? idA = room.AccountA > 0 ? room.AccountA : null;
        long? idB = room.AccountB > 0 ? room.AccountB : null;
        bool winnerIsA = snap.Winner.Value == BattleSide.A;

        await using var db = await _dbFactory.CreateDbContextAsync();
        var accA = idA is not null ? await db.Accounts.FindAsync(idA.Value) : null;
        var accB = idB is not null ? await db.Accounts.FindAsync(idB.Value) : null;

        int rounds = Math.Max(1, snap.Rounds);
        double dealtA = Math.Max(1, snap.DealtA), takenA = Math.Max(1, snap.TakenA);
        double dealtB = Math.Max(1, snap.DealtB), takenB = Math.Max(1, snap.TakenB);

        double ratingA = EloCalculator.ComputeRating(dealtA, takenA, Random.Shared.Next(10));
        double ratingB = EloCalculator.ComputeRating(dealtB, takenB, Random.Shared.Next(10));
        double adrA = EloCalculator.Round2(dealtA / rounds);
        double adrB = EloCalculator.Round2(dealtB / rounds);

        int oldEloA = accA?.Elo ?? 1200;
        int oldEloB = accB?.Elo ?? 1200;
        int placementsA = accA?.PlacementsLeft ?? 0;
        int placementsB = accB?.PlacementsLeft ?? 0;
        int gamesBeforeA = accA is null ? 0 : accA.Wins + accA.Losses;
        int gamesBeforeB = accB is null ? 0 : accB.Wins + accB.Losses;

        int eloDeltaA = EloCalculator.ComputeEloDelta(winnerIsA, ratingA, oldEloA, oldEloB, placementsA, gamesBeforeA);
        int eloDeltaB = EloCalculator.ComputeEloDelta(!winnerIsA, ratingB, oldEloB, oldEloA, placementsB, gamesBeforeB);

        if (accA is not null)
            ApplyAccountResult(accA, winnerIsA, eloDeltaA, ratingA);
        if (accB is not null)
            ApplyAccountResult(accB, !winnerIsA, eloDeltaB, ratingB);

        var record = new MatchRecord
        {
            RoomId = room.Id,
            CreatedAt = DateTime.UtcNow,
            WinnerAccountId = winnerIsA ? idA : idB,
            LoserAccountId = winnerIsA ? idB : idA,
            Rounds = snap.Rounds,
            WinnerKills = winnerIsA ? snap.KillsA : snap.KillsB,
            LoserKills = winnerIsA ? snap.KillsB : snap.KillsA,
            Reason = snap.Reason.Value.ToString(),
            PlayerAAccountId = idA,
            PlayerBAccountId = idB,
            PlayerAName = accA?.Username ?? "玩家A",
            PlayerBName = accB?.Username ?? "玩家B",
            EloA = oldEloA,
            EloB = oldEloB,
            EloDeltaA = eloDeltaA,
            EloDeltaB = eloDeltaB,
            RatingA = ratingA,
            RatingB = ratingB,
            RatingAfterA = accA?.Rating ?? ratingA,
            RatingAfterB = accB?.Rating ?? ratingB,
            KillsA = snap.KillsA,
            DeathsA = snap.DeathsA,
            KillsB = snap.KillsB,
            DeathsB = snap.DeathsB,
            AdrA = adrA,
            AdrB = adrB,
            PlacementsLeftA = accA?.PlacementsLeft ?? 0,
            PlacementsLeftB = accB?.PlacementsLeft ?? 0,
            PicksA = string.Join(",", room.PicksA),
            PicksB = string.Join(",", room.PicksB),
            BansA = string.Join(",", room.BansA),
            BansB = string.Join(",", room.BansB),
            ServerName = _serverName,
            HostIp = _hostIp,
        };
        db.MatchRecords.Add(record);
        await db.SaveChangesAsync();
        _logger.LogInformation(
            "对局 {RoomId} 已结算：胜者 {Winner}，{Rounds} 回合，Elo {EloA}{DeltaA:+0;-0} / {EloB}{DeltaB:+0;-0}",
            room.Id, winnerIsA ? idA : idB, snap.Rounds, oldEloA, eloDeltaA, oldEloB, eloDeltaB);
    }

    /// <summary>按原版 Fight.java 胜/负分支更新账户赛季数据、Elo、Rating 与 Best 记录。</summary>
    private static void ApplyAccountResult(Account account, bool won, int eloDelta, double matchRating)
    {
        if (won)
        {
            account.Wins++;
            if (account.PlacementsLeft > 0)
                account.PlacementsLeft--;
        }
        else
        {
            account.Losses++;
        }

        account.Elo = Math.Max(0, account.Elo + eloDelta);
        int newSeasonGames = account.Wins + account.Losses;
        account.Rating = EloCalculator.UpdateAccountRating(account.Rating, matchRating, newSeasonGames);
        account.RatingGames = newSeasonGames;

        if (account.Elo > account.BestElo)
            account.BestElo = account.Elo;
        if (matchRating > account.BestRating)
            account.BestRating = matchRating;

        string rank = SeasonCalculator.RankFor(account.Elo, account.PlacementsLeft);
        if (SeasonCalculator.RankWeight(rank) > SeasonCalculator.RankWeight(account.BestRank))
            account.BestRank = rank;
    }
}
