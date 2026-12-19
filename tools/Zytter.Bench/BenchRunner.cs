using System.Diagnostics;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Zytter.Core.Ai;
using Zytter.Core.Battle;
using Zytter.Core.Common;
using Zytter.Core.Data;
using Zytter.Core.Drafting;
using Zytter.Server.Features.Accounts;
using Zytter.Server.Features.Battle;
using Zytter.Server.Features.Season;
using Zytter.Server.Persistence;

namespace Zytter.Bench;

/// <summary>
/// 无头 AI 对 AI 平衡性测试执行器：
/// - 10 个真实账号两两配对，运行指定场次（默认 10 账号 / 1000 局）
/// - 每局使用权威 DraftSession + BattleSession + 双方独立 AiDriver
/// - 终局由 MatchRecorder 正常落库（MatchRecords / Account Elo / HeroRatings）
/// - 汇总 BP、胜率（含 95% Wilson 区间）、英雄场上表现、技能释放与逐场样本
/// </summary>
public sealed class BenchRunner
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly AccountService _accounts;
    private readonly MatchRecorder _recorder;
    private readonly ILogger<BenchRunner> _logger;
    private readonly BenchOptions _options;
    private readonly GameDataCatalog _catalog = GameDataCatalog.LoadDefault();

    private const double TickSeconds = 0.25;
    private const double DraftTickSeconds = 0.25;

    public BenchRunner(
        IDbContextFactory<AppDbContext> dbFactory,
        AccountService accounts,
        MatchRecorder recorder,
        ILogger<BenchRunner> logger,
        BenchOptions options)
    {
        _dbFactory = dbFactory;
        _accounts = accounts;
        _recorder = recorder;
        _logger = logger;
        _options = options;
    }

    private sealed record BenchAccount(long Id, string Username);

    private readonly record struct HeroCounts(int Play, int Ban, int Pick, int Win);

    private sealed class SideSplit
    {
        public int PicksA;
        public int WinsA;
        public int PicksB;
        public int WinsB;
    }

    public async Task<int> RunAsync()
    {
        Console.WriteLine($"准备 {_options.Accounts} 个账号 / {_options.Matches} 局；数据库：{_options.DbPath}");
        var accounts = await EnsureAccountsAsync();
        Console.WriteLine($"账号就绪：{string.Join("、", accounts.Select(a => $"{a.Username}(#{a.Id})"))}");

        var baselineHeroRatings = await SnapshotHeroRatingsAsync();
        long baselineRecordId = await GetMaxRecordIdAsync();
        var aggregate = new RunAggregate();
        var sideACounts = accounts.ToDictionary(a => a.Id, _ => 0);
        var rotation = accounts.ToArray();

        int total = _options.Matches;
        int done = 0;
        int wave = 0;
        int pairsPerWave = accounts.Count / 2;
        int progressStep = total <= 50 ? Math.Max(1, total / 5) : Math.Max(1, total / 20);
        var sw = Stopwatch.StartNew();

        while (done < total)
        {
            for (int i = 0; i < pairsPerWave && done < total; i++)
            {
                var a = rotation[i];
                var b = rotation[rotation.Length - 1 - i];

                // 先手/后手平衡：优先让拿 A 次数更少的一方当 A；次数相同则交替
                if (sideACounts[a.Id] > sideACounts[b.Id]
                    || (sideACounts[a.Id] == sideACounts[b.Id] && ((wave + i) & 1) == 1))
                {
                    (a, b) = (b, a);
                }
                sideACounts[a.Id]++;

                ulong seed = DeriveSeed(_options.Seed, done);
                await SimulateAndRecordAsync(done, a, b, seed, aggregate);
                done++;

                if (done % progressStep == 0 || done == total)
                {
                    double elapsed = sw.Elapsed.TotalSeconds;
                    double rate = done / Math.Max(0.001, elapsed);
                    string eta = done < total
                        ? $"，预计剩余 {(total - done) / Math.Max(0.001, rate):0} 秒"
                        : "";
                    Console.WriteLine($"[{done,4}/{total}] 已用 {elapsed:0.0}s，{rate:0.0} 局/秒{eta}");
                }
            }

            // 圆桌轮转：固定第 1 位，其余整体右移一位，保证各账号对手分布均匀
            if (rotation.Length > 1)
            {
                var next = new BenchAccount[rotation.Length];
                next[0] = rotation[0];
                next[1] = rotation[^1];
                for (int k = 1; k < rotation.Length - 1; k++)
                    next[k + 1] = rotation[k];
                rotation = next;
            }
            wave++;
        }

        sw.Stop();
        var report = await BuildReportAsync(accounts, baselineRecordId, baselineHeroRatings, aggregate, sw.Elapsed);
        var files = await ReportWriter.WriteAsync(_options, report);
        PrintSummary(report, files);

        if (report.Overview.RecordedMatches != _options.Matches)
        {
            Console.Error.WriteLine($"警告：目标 {_options.Matches} 局，实际落库 {report.Overview.RecordedMatches} 局，请检查日志。");
            return 2;
        }
        return 0;
    }

    // ==================== 账号 ====================

    private async Task<List<BenchAccount>> EnsureAccountsAsync()
    {
        var list = new List<BenchAccount>(_options.Accounts);
        for (int i = 1; i <= _options.Accounts; i++)
        {
            string name = _options.AccountName(i);
            var reg = await _accounts.RegisterAsync(name, _options.Password);
            if (reg.Success && reg.AccountId is { } newId)
            {
                list.Add(new BenchAccount(newId, name));
                continue;
            }

            // 已存在：用相同测试口令登录复用（重复运行 / 追加样本时不换账号）
            var login = await _accounts.LoginAsync(name, _options.Password);
            if (login.Success && login.AccountId is { } existingId)
            {
                list.Add(new BenchAccount(existingId, name));
                continue;
            }

            throw new InvalidOperationException(
                $"无法准备账号 {name}：注册失败（{reg.Error}），登录复用也失败（{login.Error}）。" +
                "请使用 --fresh 重建测试库，或更换 --prefix / --password。");
        }
        return list;
    }

    private async Task<Dictionary<int, HeroCounts>> SnapshotHeroRatingsAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var rows = await db.HeroRatings.AsNoTracking().ToListAsync();
        return rows.ToDictionary(r => r.HeroId, r => new HeroCounts(r.Play, r.Ban, r.Pick, r.Win));
    }

    private async Task<long> GetMaxRecordIdAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        return await db.MatchRecords.MaxAsync(r => (long?)r.Id) ?? 0;
    }

    // ==================== 单场模拟 ====================

    private async Task SimulateAndRecordAsync(int matchIndex, BenchAccount a, BenchAccount b, ulong seed, RunAggregate aggregate)
    {
        var roomId = Guid.NewGuid();

        // 1. 禁选：双方独立 AI 决策（各自保留本局体系策略）
        var draftDriverA = new AiDriver { Rng = new Random(DeriveInt(seed, 11)) };
        var draftDriverB = new AiDriver { Rng = new Random(DeriveInt(seed, 22)) };
        var draft = new DraftSession(roomId, _catalog.Heroes.Keys.ToList());
        draft.Start();

        int draftGuard = 0;
        while (!draft.IsCompleted)
        {
            draftDriverA.TickDraft(draft, "A");
            draftDriverB.TickDraft(draft, "B");
            if (draft.IsCompleted) break;
            draft.Tick(DraftTickSeconds);
            if (++draftGuard > 100_000)
                throw new TimeoutException($"第 {matchIndex + 1} 局禁选未在预期步数内结束");
        }

        if (draft.Result is not { } result)
            throw new InvalidOperationException($"第 {matchIndex + 1} 局禁选作废（未形成双方阵容）");

        // 2. 战斗：权威引擎 + 双方独立 AI 驱动器
        var session = new BattleSession(
            _catalog,
            new BattleConfig(),
            new SeededRng(seed),
            result.RosterA.Select(id => _catalog.GetHero(id)).ToList(),
            result.RosterB.Select(id => _catalog.GetHero(id)).ToList());

        var telemetry = new MatchTelemetry(session, _catalog, result.RosterA, result.RosterB, aggregate);
        session.EventEmitted += telemetry.OnEvent;
        telemetry.Begin();

        var battleDriverA = new AiDriver { Rng = new Random(DeriveInt(seed, 33)) };
        var battleDriverB = new AiDriver { Rng = new Random(DeriveInt(seed, 44)) };

        session.Start();
        int battleGuard = 0;
        while (!session.IsFinished)
        {
            battleDriverA.TickBattle(session, BattleSide.A, roomId);
            battleDriverB.TickBattle(session, BattleSide.B, roomId);
            if (!session.IsFinished)
                session.Tick(TickSeconds);
            if (++battleGuard > 5_000_000)
                throw new TimeoutException($"第 {matchIndex + 1} 局战斗未在预期步数内结束（Round {session.Round}）");
        }

        telemetry.Finalize(session);

        // 3. 正常结算落库（与线上对局同一套 MatchRecorder：Elo/Rating/MatchRecord/HeroRatings）
        var room = new BattleRoom
        {
            Id = roomId,
            AccountA = a.Id,
            AccountB = b.Id,
            Session = session,
            BansA = draft.BansA.ToArray(),
            BansB = draft.BansB.ToArray(),
            PicksA = draft.PicksA.ToArray(),
            PicksB = draft.PicksB.ToArray(),
        };
        await _recorder.RecordAsync(room);

        _logger.LogDebug(
            "第 {Index} 局完成：{A} vs {B}，胜者 {Winner}，原因 {Reason}，回合 {Rounds}",
            matchIndex + 1, a.Username, b.Username, session.Winner, session.WinReason, session.Round);
    }

    // ==================== 报告 ====================

    private async Task<BalanceReport> BuildReportAsync(
        List<BenchAccount> accounts,
        long baselineRecordId,
        Dictionary<int, HeroCounts> baselineRatings,
        RunAggregate aggregate,
        TimeSpan elapsed)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();

        var benchIds = accounts.Select(a => a.Id).ToHashSet();
        var rawRecords = await db.MatchRecords.AsNoTracking()
            .Where(r => r.Id > baselineRecordId)
            .OrderBy(r => r.Id)
            .ToListAsync();
        var records = rawRecords
            .Where(r => r.PlayerAAccountId is { } pa && r.PlayerBAccountId is { } pb
                        && benchIds.Contains(pa) && benchIds.Contains(pb))
            .ToList();

        var accountRows = await db.Accounts.AsNoTracking()
            .Where(a => benchIds.Contains(a.Id))
            .OrderBy(a => a.Username)
            .ToListAsync();
        var afterRatings = await db.HeroRatings.AsNoTracking().ToDictionaryAsync(r => r.HeroId);

        var report = new BalanceReport
        {
            GeneratedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            DatabasePath = _options.DbPath,
            RequestedAccounts = _options.Accounts,
            RequestedMatches = _options.Matches,
            Seed = _options.Seed,
            ElapsedSeconds = Math.Round(elapsed.TotalSeconds, 2),
        };

        int recorded = records.Count;
        int sideAWins = records.Count(r => r.WinnerAccountId is not null
                                            && r.PlayerAAccountId is not null
                                            && r.WinnerAccountId == r.PlayerAAccountId);
        var overview = new RunOverview
        {
            RecordedMatches = recorded,
            RequestedMatches = _options.Matches,
            AvgRounds = Avg(records.Select(r => (double)r.Rounds)),
            AvgKillsPerMatch = Avg(records.Select(r => (double)(r.KillsA + r.KillsB))),
            AvgAdrA = Avg(records.Select(r => r.AdrA)),
            AvgAdrB = Avg(records.Select(r => r.AdrB)),
            AvgRatingA = Avg(records.Select(r => r.RatingA)),
            AvgRatingB = Avg(records.Select(r => r.RatingB)),
            SideAWins = sideAWins,
            SideAWinRate = recorded > 0 ? Math.Round(100.0 * sideAWins / recorded, 2) : 0,
            HeroPickSlots = records.Sum(r => ParseIds(r.PicksA).Length + ParseIds(r.PicksB).Length),
            HeroBanSlots = records.Sum(r => ParseIds(r.BansA).Count(id => id > 0) + ParseIds(r.BansB).Count(id => id > 0)),
            TotalBasicAttacks = aggregate.Heroes.Values.Sum(h => h.BasicAttacks),
            TotalSkillCasts = aggregate.SkillCasts.Values.Sum(),
            ReasonCounts = records.GroupBy(r => r.Reason).OrderByDescending(g => g.Count())
                .ToDictionary(g => g.Key, g => g.Count()),
        };
        report.Overview = overview;

        // 账号榜
        foreach (var a in accountRows)
        {
            int games = a.Wins + a.Losses;
            report.Accounts.Add(new AccountReportRow
            {
                AccountId = a.Id,
                Username = a.Username,
                Games = games,
                Wins = a.Wins,
                Losses = a.Losses,
                WinRate = games > 0 ? Math.Round(100.0 * a.Wins / games, 2) : 0,
                Elo = a.Elo,
                BestElo = a.BestElo,
                PlacementsLeft = a.PlacementsLeft,
                Rating = Math.Round(a.Rating, 2),
                BestRating = Math.Round(a.BestRating, 2),
                Rank = SeasonCalculator.RankFor(a.Elo, a.PlacementsLeft),
                BestRank = a.BestRank,
            });
        }

        // 英雄：BP/胜率取 HeroRatings 本次增量（与游戏内 /heroes/stats 同源）
        int playDenominator = Math.Max(1, recorded);
        double baselineA = recorded > 0 ? (double)sideAWins / recorded : 0.5;
        double baselineB = 1.0 - baselineA;

        // 逐场从 PicksA/PicksB 统计每个英雄在 A/B 两侧各自的选用与胜场（用于去先手偏差）
        var sideSplits = new Dictionary<int, SideSplit>();
        SideSplit Split(int heroId)
        {
            if (!sideSplits.TryGetValue(heroId, out var split))
            {
                split = new SideSplit();
                sideSplits[heroId] = split;
            }
            return split;
        }
        foreach (var r in records)
        {
            bool winnerIsA = r.WinnerAccountId is not null && r.WinnerAccountId == r.PlayerAAccountId;
            bool winnerIsB = r.WinnerAccountId is not null && r.WinnerAccountId == r.PlayerBAccountId;
            foreach (int id in ParseIds(r.PicksA))
            {
                if (id <= 0) continue;
                var s = Split(id);
                s.PicksA++;
                if (winnerIsA) s.WinsA++;
            }
            foreach (int id in ParseIds(r.PicksB))
            {
                if (id <= 0) continue;
                var s = Split(id);
                s.PicksB++;
                if (winnerIsB) s.WinsB++;
            }
        }

        var heroRows = new List<HeroReportRow>();
        foreach (var hero in _catalog.Heroes.Values.OrderBy(h => h.Id))
        {
            var before = baselineRatings.GetValueOrDefault(hero.Id);
            var after = afterRatings.TryGetValue(hero.Id, out var rating) ? rating : null;
            int picks = Math.Max(0, (after?.Pick ?? 0) - before.Pick);
            int bans = Math.Max(0, (after?.Ban ?? 0) - before.Ban);
            int wins = Math.Max(0, (after?.Win ?? 0) - before.Win);
            var split = sideSplits.GetValueOrDefault(hero.Id) ?? new SideSplit();

            int heroPlayed = aggregate.Hero(hero.Id).Played;
            int deaths = aggregate.Hero(hero.Id).Deaths;
            double avgDamage = heroPlayed > 0 ? Math.Round(aggregate.Hero(hero.Id).DamageDealt / heroPlayed, 2) : 0;
            double avgRounds = heroPlayed > 0 ? Math.Round(aggregate.Hero(hero.Id).RoundsSurvived / (double)heroPlayed, 2) : 0;

            double? winRate = picks > 0 ? Math.Round(100.0 * wins / picks, 2) : null;
            double? ciLow = null, ciHigh = null;
            string rawVerdict = "样本不足";
            if (picks > 0)
            {
                var (lo, hi) = Wilson(wins, picks, 1.96);
                ciLow = Math.Round(lo * 100, 2);
                ciHigh = Math.Round(hi * 100, 2);
                rawVerdict = lo > 0.5 ? "原始95%CI高于50%" : hi < 0.5 ? "原始95%CI低于50%" : "原始未偏离50%";
            }

            double? winRateA = split.PicksA > 0 ? Math.Round(100.0 * split.WinsA / split.PicksA, 2) : null;
            double? winRateB = split.PicksB > 0 ? Math.Round(100.0 * split.WinsB / split.PicksB, 2) : null;

            // 去先手偏差：用 A/B 各自基准胜率计算期望胜场，把英雄表现拉回中性 50%
            double? adjusted = null, adjLow = null, adjHigh = null;
            string verdict = rawVerdict;
            if (picks > 0)
            {
                double expected = split.PicksA * baselineA + split.PicksB * baselineB;
                double variance = split.PicksA * baselineA * (1 - baselineA) + split.PicksB * baselineB * (1 - baselineB);
                if (variance > 1e-9)
                {
                    double adj = 0.5 + (wins - expected) / picks;
                    double se = Math.Sqrt(variance) / picks;
                    double lo = Math.Clamp(adj - 1.96 * se, 0.0, 1.0);
                    double hi = Math.Clamp(adj + 1.96 * se, 0.0, 1.0);
                    adjusted = Math.Round(adj * 100, 2);
                    adjLow = Math.Round(lo * 100, 2);
                    adjHigh = Math.Round(hi * 100, 2);
                    verdict = lo > 0.5 ? "校正后显著偏高" : hi < 0.5 ? "校正后显著偏低" : "校正后未偏离50%";
                }
            }

            heroRows.Add(new HeroReportRow
            {
                HeroId = hero.Id,
                HeroName = hero.Name,
                Picks = picks,
                PickRate = Math.Round(100.0 * picks / playDenominator, 2),
                Bans = bans,
                BanRate = Math.Round(100.0 * bans / playDenominator, 2),
                PresenceRate = Math.Round(100.0 * (picks + bans) / playDenominator, 2),
                Wins = wins,
                WinRate = winRate,
                WinRateCiLow = ciLow,
                WinRateCiHigh = ciHigh,
                RawVerdict = rawVerdict,
                PicksA = split.PicksA,
                WinsA = split.WinsA,
                WinRateA = winRateA,
                PicksB = split.PicksB,
                WinsB = split.WinsB,
                WinRateB = winRateB,
                AdjustedWinRate = adjusted,
                AdjustedWinRateCiLow = adjLow,
                AdjustedWinRateCiHigh = adjHigh,
                Verdict = verdict,
                Played = heroPlayed,
                Deaths = deaths,
                DeathRate = heroPlayed > 0 ? Math.Round(100.0 * deaths / heroPlayed, 2) : 0,
                AvgDamage = avgDamage,
                AvgRounds = avgRounds,
                BasicAttacks = aggregate.Hero(hero.Id).BasicAttacks,
                SkillCasts = aggregate.Hero(hero.Id).SkillCasts,
            });
        }
        report.Heroes = heroRows
            .OrderByDescending(h => h.AdjustedWinRate ?? h.WinRate ?? -1)
            .ThenByDescending(h => h.Picks)
            .ThenBy(h => h.HeroId)
            .ToList();

        // 技能释放次数（全部技能都列出，未释放为 0）
        foreach (var skill in _catalog.Skills.Values.OrderBy(s => s.Id))
        {
            int casts = aggregate.SkillCasts.GetValueOrDefault(skill.Id);
            report.Skills.Add(new SkillReportRow
            {
                SkillId = skill.Id,
                SkillName = skill.Name,
                HeroName = skill.Hero,
                Casts = casts,
                CastsPerMatch = recorded > 0 ? Math.Round((double)casts / recorded, 2) : 0,
            });
        }
        report.Skills = report.Skills.OrderByDescending(s => s.Casts).ThenBy(s => s.SkillId).ToList();

        // 逐场样本
        foreach (var r in records)
        {
            string winner = r.WinnerAccountId is null ? "平局"
                : r.WinnerAccountId == r.PlayerAAccountId ? r.PlayerAName
                : r.WinnerAccountId == r.PlayerBAccountId ? r.PlayerBName
                : $"账号#{r.WinnerAccountId}";
            report.Matches.Add(new MatchReportRow
            {
                Id = r.Id,
                RoomId = r.RoomId.ToString(),
                CreatedAt = r.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                PlayerA = r.PlayerAName,
                PlayerB = r.PlayerBName,
                Winner = winner,
                Reason = r.Reason,
                Rounds = r.Rounds,
                KillsA = r.KillsA,
                KillsB = r.KillsB,
                DeathsA = r.DeathsA,
                DeathsB = r.DeathsB,
                AdrA = Math.Round(r.AdrA, 2),
                AdrB = Math.Round(r.AdrB, 2),
                RatingA = Math.Round(r.RatingA, 2),
                RatingB = Math.Round(r.RatingB, 2),
                EloA = r.EloA,
                EloB = r.EloB,
                EloDeltaA = r.EloDeltaA,
                EloDeltaB = r.EloDeltaB,
                PicksA = r.PicksA,
                PicksB = r.PicksB,
                BansA = r.BansA,
                BansB = r.BansB,
            });
        }

        return report;
    }

    private void PrintSummary(BalanceReport report, ReportFiles files)
    {
        var o = report.Overview;
        Console.WriteLine();
        Console.WriteLine("================ 平衡性测试完成 ================");
        Console.WriteLine($"实际对局：{o.RecordedMatches}/{o.RequestedMatches} ｜ 平均回合 {o.AvgRounds:0.00}");
        Console.WriteLine($"A 方（房主/先选）胜率 {o.SideAWinRate:0.0}% ｜ 胜负原因：" + string.Join("，", o.ReasonCounts.Select(kv => $"{kv.Key}={kv.Value}")));
        Console.WriteLine("去先手偏差胜率 · 前 5（括号内为校正 95%CI）：");
        foreach (var h in report.Heroes.Where(h => h.AdjustedWinRate is not null).Take(5))
            Console.WriteLine($"  {h.HeroName}：校后 {h.AdjustedWinRate:0.0}%（{h.AdjustedWinRateCiLow:0.0}%–{h.AdjustedWinRateCiHigh:0.0}%）｜ 原始 {h.WinRate:0.0}%（{h.Wins}/{h.Picks}，A {h.PicksA}/B {h.PicksB}）｜ 选 {h.PickRate:0.0}% 禁 {h.BanRate:0.0}% ｜ {h.Verdict}");
        Console.WriteLine("去先手偏差胜率 · 后 5：");
        foreach (var h in report.Heroes.Where(h => h.AdjustedWinRate is not null).Reverse().Take(5))
            Console.WriteLine($"  {h.HeroName}：校后 {h.AdjustedWinRate:0.0}%（{h.AdjustedWinRateCiLow:0.0}%–{h.AdjustedWinRateCiHigh:0.0}%）｜ 原始 {h.WinRate:0.0}%（{h.Wins}/{h.Picks}，A {h.PicksA}/B {h.PicksB}）｜ 选 {h.PickRate:0.0}% 禁 {h.BanRate:0.0}% ｜ {h.Verdict}");
        Console.WriteLine("报告文件：");
        Console.WriteLine($"  Markdown : {files.Markdown}");
        Console.WriteLine($"  JSON     : {files.Json}");
        Console.WriteLine($"  英雄 CSV : {files.HeroesCsv}");
        Console.WriteLine($"  账号 CSV : {files.AccountsCsv}");
        Console.WriteLine($"  技能 CSV : {files.SkillsCsv}");
        Console.WriteLine($"  对局 CSV : {files.MatchesCsv}");
    }

    // ==================== 工具函数 ====================

    private static double Avg(IEnumerable<double> values)
    {
        double sum = 0;
        int n = 0;
        foreach (double v in values) { sum += v; n++; }
        return n > 0 ? Math.Round(sum / n, 2) : 0;
    }

    private static int[] ParseIds(string csv) =>
        string.IsNullOrWhiteSpace(csv)
            ? Array.Empty<int>()
            : csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => int.TryParse(s, out int v) ? v : 0)
                .ToArray();

    /// <summary>Wilson 胜率置信区间（返回比例 0..1）。</summary>
    private static (double Low, double High) Wilson(int wins, int n, double z)
    {
        double p = (double)wins / n;
        double z2 = z * z;
        double denom = 1 + z2 / n;
        double center = (p + z2 / (2 * n)) / denom;
        double half = z * Math.Sqrt((p * (1 - p) + z2 / (4 * n)) / n) / denom;
        return (Math.Max(0, center - half), Math.Min(1, center + half));
    }

    private static ulong DeriveSeed(int seed, int index)
    {
        ulong x = unchecked((ulong)(uint)seed * 0x9E3779B97F4A7C15UL ^ (ulong)(index + 1) * 0xBF58476D1CE4E5B9UL);
        x ^= x >> 30;
        x *= 0xBF58476D1CE4E5B9UL;
        x ^= x >> 27;
        return x == 0 ? 1UL : x;
    }

    private static int DeriveInt(ulong seed, int salt)
    {
        ulong x = seed ^ ((ulong)(uint)salt * 0x94D049BB133111EBUL);
        x ^= x >> 33;
        return (int)(x & 0x7FFFFFFF);
    }
}

/// <summary>一次实验累计的 AI 场上表现数据（仅 BattleSession 过程中可观测，数据库不存）。</summary>
public sealed class RunAggregate
{
    public Dictionary<int, HeroRuntimeStats> Heroes { get; } = new();
    public Dictionary<int, int> SkillCasts { get; } = new();

    public HeroRuntimeStats Hero(int heroId)
    {
        if (!Heroes.TryGetValue(heroId, out var stats))
        {
            stats = new HeroRuntimeStats();
            Heroes[heroId] = stats;
        }
        return stats;
    }
}

public sealed class HeroRuntimeStats
{
    public int Played;
    public int Deaths;
    public int RoundsSurvived;
    public int BasicAttacks;
    public int SkillCasts;
    public double DamageDealt;
}

/// <summary>从 BattleSession 事件流提取每英雄上场/伤害/存活/技能释放数据。</summary>
internal sealed class MatchTelemetry
{
    private readonly BattleSession _session;
    private readonly GameDataCatalog _catalog;
    private readonly RunAggregate _aggregate;
    private readonly int[] _rosterA;
    private readonly int[] _rosterB;
    private readonly Dictionary<BattleSide, int> _currentHero = new();
    private readonly HashSet<int> _capturedCombatantIds = new();
    private readonly Dictionary<string, int> _heroIdByName = new(StringComparer.Ordinal);

    public MatchTelemetry(BattleSession session, GameDataCatalog catalog, int[] rosterA, int[] rosterB, RunAggregate aggregate)
    {
        _session = session;
        _catalog = catalog;
        _rosterA = rosterA;
        _rosterB = rosterB;
        _aggregate = aggregate;
        foreach (var hero in catalog.Heroes.Values)
            _heroIdByName.TryAdd(hero.Name, hero.Id);
    }

    public void Begin()
    {
        Enter(BattleSide.A, _rosterA[0]);
        Enter(BattleSide.B, _rosterB[0]);
    }

    private void Enter(BattleSide side, int heroId)
    {
        _currentHero[side] = heroId;
        _aggregate.Hero(heroId).Played++;
    }

    public void OnEvent(BattleEvent e)
    {
        switch (e)
        {
            case HeroSwitchedEvent sw:
                if (_heroIdByName.TryGetValue(sw.HeroName, out int heroId))
                    Enter(sw.Side, heroId);
                break;

            case HeroDiedEvent died:
                {
                    // 事件仍在阵亡英雄作为 Current 时发出（2 秒后才换人）
                    var combatant = _session.Player(died.Side).Current;
                    if (combatant is not null)
                        Capture(combatant, isDeath: true);
                    break;
                }

            case BasicAttackEvent attack:
                if (_currentHero.TryGetValue(attack.Side, out int attackerHero))
                    _aggregate.Hero(attackerHero).BasicAttacks++;
                break;

            case SkillCastEvent cast:
                if (_currentHero.TryGetValue(cast.Side, out int casterHero))
                {
                    _aggregate.Hero(casterHero).SkillCasts++;
                    _aggregate.SkillCasts[cast.SkillId] = _aggregate.SkillCasts.GetValueOrDefault(cast.SkillId) + 1;
                }
                break;
        }
    }

    public void Finalize(BattleSession session)
    {
        foreach (var side in new[] { BattleSide.A, BattleSide.B })
        {
            var current = session.Player(side).Current;
            if (current is not null)
                Capture(current, isDeath: false);
        }
    }

    private void Capture(Combatant combatant, bool isDeath)
    {
        if (!_capturedCombatantIds.Add(combatant.Id)) return;
        var stats = _aggregate.Hero(combatant.Hero.Id);
        stats.DamageDealt += combatant.DamageDealt;
        stats.RoundsSurvived += combatant.HeroTime;
        if (isDeath) stats.Deaths++;
    }
}
