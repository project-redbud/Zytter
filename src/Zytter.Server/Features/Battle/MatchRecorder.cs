using Microsoft.EntityFrameworkCore;
using Zytter.Core.Battle;
using Zytter.Core.Data;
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
        await ApplyHeroStatsAsync(db, room, winnerIsA);
        await db.SaveChangesAsync();
        _logger.LogInformation(
            "对局 {RoomId} 已结算：胜者 {Winner}，{Rounds} 回合，Elo {EloA}{DeltaA:+0;-0} / {EloB}{DeltaB:+0;-0}",
            room.Id, winnerIsA ? idA : idB, snap.Rounds, oldEloA, eloDeltaA, oldEloB, eloDeltaB);
    }

    /// <summary>
    /// 累计英雄统计（复刻原版 herorating / addherorate，但修正为每场只记 1 次）：
    /// 所有英雄 Play+1；双方禁用条目（跳过禁用的 0 忽略）各 Ban+1；双方选用条目各 Pick+1；胜方选用的英雄 Win+1。
    /// </summary>
    private static async Task ApplyHeroStatsAsync(AppDbContext db, BattleRoom room, bool winnerIsA)
    {
        var heroIds = GameDataCatalog.LoadDefault().Heroes.Keys.ToHashSet();
        var ratings = await db.HeroRatings.ToDictionaryAsync(r => r.HeroId);
        ApplyHeroStats(ratings, heroIds, room.PicksA, room.PicksB, room.BansA, room.BansB, winnerIsA);
        foreach (var rating in ratings.Values)
        {
            if (db.Entry(rating).State == EntityState.Detached)
                db.HeroRatings.Add(rating);
        }
    }

    /// <summary>
    /// 历史对局回填（首次启用英雄统计时执行）：HeroRatings 为空则用已有 MatchRecords 重算。
    /// 仅统计含双方 Pick 且能判定胜负的记录；老版本残缺记录自动跳过。
    /// </summary>
    public async Task BackfillHeroStatsIfEmptyAsync()
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            if (await db.HeroRatings.AnyAsync()) return;
            var records = await db.MatchRecords.AsNoTracking()
                .Where(r => r.PicksA != "" && r.PicksB != "")
                .OrderBy(r => r.Id)
                .ToListAsync();
            if (records.Count == 0) return;

            var heroIds = GameDataCatalog.LoadDefault().Heroes.Keys.ToHashSet();
            var ratings = new Dictionary<int, HeroRating>();
            foreach (var r in records)
            {
                if (r.PlayerAAccountId is null || r.PlayerBAccountId is null || r.WinnerAccountId is null)
                    continue;
                bool winnerIsA = r.WinnerAccountId == r.PlayerAAccountId;
                ApplyHeroStats(ratings, heroIds, ParseIds(r.PicksA), ParseIds(r.PicksB),
                    ParseIds(r.BansA), ParseIds(r.BansB), winnerIsA);
            }
            if (ratings.Count == 0) return;
            db.HeroRatings.AddRange(ratings.Values);
            await db.SaveChangesAsync();
            _logger.LogInformation("英雄统计已从 {Count} 条历史对局回填", records.Count);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "英雄统计回填失败（已跳过，不影响启动）");
        }
    }

    private static void ApplyHeroStats(
        Dictionary<int, HeroRating> ratings, HashSet<int> validHeroIds,
        IReadOnlyList<int> picksA, IReadOnlyList<int> picksB,
        IReadOnlyList<int> bansA, IReadOnlyList<int> bansB, bool winnerIsA)
    {
        HeroRating Get(int heroId)
        {
            if (!ratings.TryGetValue(heroId, out var r))
            {
                r = new HeroRating { HeroId = heroId };
                ratings[heroId] = r;
            }
            return r;
        }

        foreach (int heroId in validHeroIds)
            Get(heroId).Play++;

        foreach (int heroId in bansA.Concat(bansB))
        {
            if (heroId > 0 && validHeroIds.Contains(heroId))
                Get(heroId).Ban++;
        }

        foreach (int heroId in picksA.Concat(picksB))
        {
            if (heroId > 0 && validHeroIds.Contains(heroId))
                Get(heroId).Pick++;
        }

        foreach (int heroId in winnerIsA ? picksA : picksB)
        {
            if (heroId > 0 && validHeroIds.Contains(heroId))
                Get(heroId).Win++;
        }
    }

    private static int[] ParseIds(string csv) =>
        string.IsNullOrWhiteSpace(csv)
            ? Array.Empty<int>()
            : csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => int.TryParse(s, out int v) ? v : 0)
                .ToArray();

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
