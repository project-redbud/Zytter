using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Zytter.Bench;

/// <summary>一次平衡性测试的完整报告（Markdown + JSON + CSV）。</summary>
public sealed class BalanceReport
{
    public string GeneratedAt { get; set; } = "";
    public string DatabasePath { get; set; } = "";
    public int RequestedAccounts { get; set; }
    public int RequestedMatches { get; set; }
    public int Seed { get; set; }
    public double ElapsedSeconds { get; set; }
    public RunOverview Overview { get; set; } = new();
    public List<AccountReportRow> Accounts { get; set; } = new();
    public List<HeroReportRow> Heroes { get; set; } = new();
    public List<SkillReportRow> Skills { get; set; } = new();
    public List<MatchReportRow> Matches { get; set; } = new();
}

public sealed class RunOverview
{
    public int RecordedMatches { get; set; }
    public int RequestedMatches { get; set; }
    public int HeroPickSlots { get; set; }
    public int HeroBanSlots { get; set; }
    public double AvgRounds { get; set; }
    public double AvgKillsPerMatch { get; set; }
    public double AvgAdrA { get; set; }
    public double AvgAdrB { get; set; }
    public double AvgRatingA { get; set; }
    public double AvgRatingB { get; set; }
    public int SideAWins { get; set; }
    public double SideAWinRate { get; set; }
    public int TotalBasicAttacks { get; set; }
    public int TotalSkillCasts { get; set; }
    public Dictionary<string, int> ReasonCounts { get; set; } = new();
}

public sealed class AccountReportRow
{
    public long AccountId { get; set; }
    public string Username { get; set; } = "";
    public int Games { get; set; }
    public int Wins { get; set; }
    public int Losses { get; set; }
    public double WinRate { get; set; }
    public int Elo { get; set; }
    public int BestElo { get; set; }
    public int PlacementsLeft { get; set; }
    public double Rating { get; set; }
    public double BestRating { get; set; }
    public string Rank { get; set; } = "";
    public string BestRank { get; set; } = "";
}

public sealed class HeroReportRow
{
    public int HeroId { get; set; }
    public string HeroName { get; set; } = "";
    public int Picks { get; set; }
    public double PickRate { get; set; }
    public int Bans { get; set; }
    public double BanRate { get; set; }
    public double PresenceRate { get; set; }
    public int Wins { get; set; }
    public double? WinRate { get; set; }
    public double? WinRateCiLow { get; set; }
    public double? WinRateCiHigh { get; set; }
    public string RawVerdict { get; set; } = "样本不足";
    public int PicksA { get; set; }
    public int WinsA { get; set; }
    public double? WinRateA { get; set; }
    public int PicksB { get; set; }
    public int WinsB { get; set; }
    public double? WinRateB { get; set; }
    public double? AdjustedWinRate { get; set; }
    public double? AdjustedWinRateCiLow { get; set; }
    public double? AdjustedWinRateCiHigh { get; set; }
    public string Verdict { get; set; } = "样本不足";
    public int Played { get; set; }
    public int Deaths { get; set; }
    public double DeathRate { get; set; }
    public double AvgDamage { get; set; }
    public double AvgRounds { get; set; }
    public int BasicAttacks { get; set; }
    public int SkillCasts { get; set; }
}

public sealed class SkillReportRow
{
    public int SkillId { get; set; }
    public string SkillName { get; set; } = "";
    public string HeroName { get; set; } = "";
    public int Casts { get; set; }
    public double CastsPerMatch { get; set; }
}

public sealed class MatchReportRow
{
    public long Id { get; set; }
    public string RoomId { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public string PlayerA { get; set; } = "";
    public string PlayerB { get; set; } = "";
    public string Winner { get; set; } = "";
    public string Reason { get; set; } = "";
    public int Rounds { get; set; }
    public int KillsA { get; set; }
    public int KillsB { get; set; }
    public int DeathsA { get; set; }
    public int DeathsB { get; set; }
    public double AdrA { get; set; }
    public double AdrB { get; set; }
    public double RatingA { get; set; }
    public double RatingB { get; set; }
    public int EloA { get; set; }
    public int EloB { get; set; }
    public int EloDeltaA { get; set; }
    public int EloDeltaB { get; set; }
    public string PicksA { get; set; } = "";
    public string PicksB { get; set; } = "";
    public string BansA { get; set; } = "";
    public string BansB { get; set; } = "";
}

public sealed record ReportFiles(
    string Markdown,
    string Json,
    string HeroesCsv,
    string AccountsCsv,
    string SkillsCsv,
    string MatchesCsv);

public static class ReportWriter
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static async Task<ReportFiles> WriteAsync(BenchOptions options, BalanceReport report)
    {
        Directory.CreateDirectory(options.OutputDir);
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", Inv);
        string stem = $"bench-{report.RequestedAccounts}x{report.RequestedMatches}-{stamp}";
        string dir = options.OutputDir;

        var files = new ReportFiles(
            Path.Combine(dir, stem + ".md"),
            Path.Combine(dir, stem + ".json"),
            Path.Combine(dir, stem + "-heroes.csv"),
            Path.Combine(dir, stem + "-accounts.csv"),
            Path.Combine(dir, stem + "-skills.csv"),
            Path.Combine(dir, stem + "-matches.csv"));

        await File.WriteAllTextAsync(files.Markdown, BuildMarkdown(report), new UTF8Encoding(false));
        var jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };
        await File.WriteAllTextAsync(files.Json, JsonSerializer.Serialize(report, jsonOptions), new UTF8Encoding(false));
        var utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        await File.WriteAllTextAsync(files.HeroesCsv, BuildHeroesCsv(report), utf8Bom);
        await File.WriteAllTextAsync(files.AccountsCsv, BuildAccountsCsv(report), utf8Bom);
        await File.WriteAllTextAsync(files.SkillsCsv, BuildSkillsCsv(report), utf8Bom);
        await File.WriteAllTextAsync(files.MatchesCsv, BuildMatchesCsv(report), utf8Bom);
        return files;
    }

    private static string BuildMarkdown(BalanceReport r)
    {
        var sb = new StringBuilder();
        var o = r.Overview;
        sb.AppendLine("# Zytter AI 平衡性测试报告");
        sb.AppendLine();
        sb.AppendLine($"- 生成时间：{r.GeneratedAt}");
        sb.AppendLine($"- 账号数：**{r.RequestedAccounts}** ｜ 目标对局：**{r.RequestedMatches}** ｜ 实际落库：**{o.RecordedMatches}**");
        sb.AppendLine($"- 随机种子：`{r.Seed}` ｜ 实际耗时：**{r.ElapsedSeconds:0.0} 秒**");
        sb.AppendLine($"- 数据库：`{r.DatabasePath}`");
        sb.AppendLine("- 模拟方式：进程内无头 AI 对 AI（每方独立 `AiDriver` / `AiBrain` / `AiDraftStrategy`，与服务器人机练习同一套决策逻辑），每局双方都是真实账号，经 `MatchRecorder` 正常写入战绩、Elo/Rating 与英雄统计。");
        sb.AppendLine();

        sb.AppendLine("## 1. 对局总览");
        sb.AppendLine();
        sb.AppendLine("| 指标 | 数值 |");
        sb.AppendLine("|---|---:|");
        sb.AppendLine($"| 实际完成对局 | {o.RecordedMatches} / {o.RequestedMatches} |");
        sb.AppendLine($"| 平均回合数 | {o.AvgRounds:0.00} |");
        sb.AppendLine($"| 场均总击杀 | {o.AvgKillsPerMatch:0.00} |");
        sb.AppendLine($"| A 方（房主/先选）胜率 | {o.SideAWinRate:0.0}%（{o.SideAWins} / {o.RecordedMatches}） |");
        sb.AppendLine($"| 平均 ADR（A / B） | {o.AvgAdrA:0.00} / {o.AvgAdrB:0.00} |");
        sb.AppendLine($"| 平均 Rating（A / B） | {o.AvgRatingA:0.00} / {o.AvgRatingB:0.00} |");
        sb.AppendLine($"| 每局英雄选用位 / 禁用位 | {o.HeroPickSlots / Math.Max(1, o.RecordedMatches)} / {o.HeroBanSlots / Math.Max(1, o.RecordedMatches)} |");
        sb.AppendLine($"| 普攻总次数（场均） | {o.TotalBasicAttacks}（{o.TotalBasicAttacks / (double)Math.Max(1, o.RecordedMatches):0.0}） |");
        sb.AppendLine($"| 技能总释放次数（场均） | {o.TotalSkillCasts}（{o.TotalSkillCasts / (double)Math.Max(1, o.RecordedMatches):0.0}） |");
        sb.AppendLine();

        sb.AppendLine("### 胜负原因分布");
        sb.AppendLine();
        sb.AppendLine("| 原因 | 场数 | 占比 |");
        sb.AppendLine("|---|---:|---:|");
        foreach (var (reason, count) in o.ReasonCounts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key))
            sb.AppendLine($"| {reason} | {count} | {Percent(count, Math.Max(1, o.RecordedMatches)):0.0}% |");
        sb.AppendLine();

        sb.AppendLine("## 2. 账号最终数据");
        sb.AppendLine();
        sb.AppendLine("| 账号 | 场次 | 胜 | 负 | 胜率 | Elo | 最高 Elo | 定级剩余 | Rating | 段位 | 最高段位 |");
        sb.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---|---|");
        foreach (var a in r.Accounts)
        {
            sb.AppendLine($"| {a.Username} | {a.Games} | {a.Wins} | {a.Losses} | {a.WinRate:0.0}% | {a.Elo} | {a.BestElo} | {a.PlacementsLeft} | {a.Rating:0.00} | {a.Rank} | {a.BestRank} |");
        }
        sb.AppendLine();

        sb.AppendLine("## 3. 英雄禁用 / 选用 / 原始胜率");
        sb.AppendLine();
        sb.AppendLine("> 选用率 = 选用次数 / 总对局；禁用率 = 禁用次数 / 总对局；原始胜率 = 选用方获胜次数 / 选用次数。");
        sb.AppendLine("> 原始胜率会混入先后手（房主）优势与选人顺序影响，请优先看下一节的「去先手偏差胜率」。");
        sb.AppendLine();
        sb.AppendLine("| 英雄 | 选用 | 选用率 | 禁用 | 禁用率 | BP率 | 胜场 | 原始胜率 | 原始胜率95%CI |");
        sb.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---|");
        foreach (var h in r.Heroes)
        {
            string wr = h.WinRate is { } v ? $"{v:0.0}%" : "—";
            string ci = h.WinRateCiLow is { } lo && h.WinRateCiHigh is { } hi ? $"{lo:0.0}%–{hi:0.0}%" : "—";
            sb.AppendLine($"| {h.HeroName} | {h.Picks} | {h.PickRate:0.0}% | {h.Bans} | {h.BanRate:0.0}% | {h.PresenceRate:0.0}% | {h.Wins} | {wr} | {ci} |");
        }
        sb.AppendLine();

        sb.AppendLine("## 4. 英雄胜率（去先手偏差校正）");
        sb.AppendLine();
        sb.AppendLine("> 本局 A 方（房主/先选）与 B 方基准胜率差异越大，直接看原始胜率越容易失真。");
        sb.AppendLine("> 校正方法：按该英雄在 A/B 两方的选用次数，用对应方基准胜率计算期望胜场；`去先手偏差胜率 = 50% + (实际胜场 − 期望胜场) / 选用次数`，置信区间按各侧基准二项方差做 Wilson 式近似。");
        sb.AppendLine("> 判定列：调整后 95% CI 整体高于/低于 50% 才标记；未标记只表示 1000 局样本不足以确认偏离，不等于无需调整。");
        sb.AppendLine();
        sb.AppendLine("| 英雄 | A方选用 | A方胜率 | B方选用 | B方胜率 | 去先手偏差胜率 | 调整后95%CI | 判定 |");
        sb.AppendLine("|---|---:|---:|---:|---:|---:|---|---|");
        foreach (var h in r.Heroes.OrderByDescending(x => x.AdjustedWinRate ?? x.WinRate ?? -1).ThenByDescending(x => x.Picks).ThenBy(x => x.HeroId))
        {
            string wrA = h.WinRateA is { } va ? $"{va:0.0}%" : "—";
            string wrB = h.WinRateB is { } vb ? $"{vb:0.0}%" : "—";
            string adjusted = h.AdjustedWinRate is { } adj ? $"{adj:0.0}%" : "—";
            string adjCi = h.AdjustedWinRateCiLow is { } lo && h.AdjustedWinRateCiHigh is { } hi ? $"{lo:0.0}%–{hi:0.0}%" : "—";
            sb.AppendLine($"| {h.HeroName} | {h.PicksA} | {wrA} | {h.PicksB} | {wrB} | {adjusted} | {adjCi} | {h.Verdict} |");
        }
        sb.AppendLine();

        sb.AppendLine("## 5. 英雄上场表现（仅统计实际上场英雄）");
        sb.AppendLine();
        sb.AppendLine("| 英雄 | 上场次数 | 场均伤害 | 场均存活回合 | 阵亡率 | 普攻次数 | 技能释放次数 |");
        sb.AppendLine("|---|---:|---:|---:|---:|---:|---:|");
        foreach (var h in r.Heroes.OrderByDescending(x => x.Played).ThenBy(x => x.HeroId))
        {
            sb.AppendLine($"| {h.HeroName} | {h.Played} | {h.AvgDamage:0.0} | {h.AvgRounds:0.00} | {h.DeathRate:0.0}% | {h.BasicAttacks} | {h.SkillCasts} |");
        }
        sb.AppendLine();

        sb.AppendLine("## 6. 技能释放次数");
        sb.AppendLine();
        sb.AppendLine("| 英雄 | 技能 | 释放次数 | 场均释放 |");
        sb.AppendLine("|---|---|---:|---:|");
        foreach (var s in r.Skills)
            sb.AppendLine($"| {s.HeroName} | {s.SkillName} | {s.Casts} | {s.CastsPerMatch:0.00} |");
        sb.AppendLine();

        sb.AppendLine("## 7. 输出文件");
        sb.AppendLine();
        sb.AppendLine("- 本报告 `.md` / `.json`");
        sb.AppendLine("- `*-heroes.csv`：英雄 BP、胜率、置信区间、场上表现");
        sb.AppendLine("- `*-accounts.csv`：10 个测试账号最终战绩");
        sb.AppendLine("- `*-skills.csv`：全部技能释放次数");
        sb.AppendLine("- `*-matches.csv`：逐场对局原始样本（1000 行）");
        sb.AppendLine();
        sb.AppendLine("> 免责声明：AI 对战样本反映的是「当前 AI 决策水平下的相对强度」，不是真人环境的绝对胜率；请结合禁用率、选用率、伤害/存活表现与版本设计意图综合判断。");
        return sb.ToString();
    }

    private static string BuildHeroesCsv(BalanceReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine("heroId,heroName,picks,pickRatePct,bans,banRatePct,presenceRatePct,wins,winRatePct,winRateCiLowPct,winRateCiHighPct,rawVerdict,picksA,winsA,winRateAPct,picksB,winsB,winRateBPct,sideAdjustedWinRatePct,sideAdjCiLowPct,sideAdjCiHighPct,verdict,played,deaths,deathRatePct,avgDamage,avgRoundsSurvived,basicAttacks,skillCasts");
        foreach (var h in r.Heroes)
        {
            sb.Append(h.HeroId).Append(',')
                .Append(Csv(h.HeroName)).Append(',')
                .Append(h.Picks).Append(',')
                .Append(F(h.PickRate)).Append(',')
                .Append(h.Bans).Append(',')
                .Append(F(h.BanRate)).Append(',')
                .Append(F(h.PresenceRate)).Append(',')
                .Append(h.Wins).Append(',')
                .Append(h.WinRate is { } wr ? F(wr) : "").Append(',')
                .Append(h.WinRateCiLow is { } lo ? F(lo) : "").Append(',')
                .Append(h.WinRateCiHigh is { } hi ? F(hi) : "").Append(',')
                .Append(Csv(h.RawVerdict)).Append(',')
                .Append(h.PicksA).Append(',')
                .Append(h.WinsA).Append(',')
                .Append(h.WinRateA is { } wra ? F(wra) : "").Append(',')
                .Append(h.PicksB).Append(',')
                .Append(h.WinsB).Append(',')
                .Append(h.WinRateB is { } wrb ? F(wrb) : "").Append(',')
                .Append(h.AdjustedWinRate is { } adj ? F(adj) : "").Append(',')
                .Append(h.AdjustedWinRateCiLow is { } alo ? F(alo) : "").Append(',')
                .Append(h.AdjustedWinRateCiHigh is { } ahi ? F(ahi) : "").Append(',')
                .Append(Csv(h.Verdict)).Append(',')
                .Append(h.Played).Append(',')
                .Append(h.Deaths).Append(',')
                .Append(F(h.DeathRate)).Append(',')
                .Append(F(h.AvgDamage)).Append(',')
                .Append(F(h.AvgRounds)).Append(',')
                .Append(h.BasicAttacks).Append(',')
                .Append(h.SkillCasts).AppendLine();
        }
        return sb.ToString();
    }

    private static string BuildAccountsCsv(BalanceReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine("accountId,username,games,wins,losses,winRatePct,elo,bestElo,placementsLeft,rating,bestRating,rank,bestRank");
        foreach (var a in r.Accounts)
        {
            sb.Append(a.AccountId).Append(',')
                .Append(Csv(a.Username)).Append(',')
                .Append(a.Games).Append(',')
                .Append(a.Wins).Append(',')
                .Append(a.Losses).Append(',')
                .Append(F(a.WinRate)).Append(',')
                .Append(a.Elo).Append(',')
                .Append(a.BestElo).Append(',')
                .Append(a.PlacementsLeft).Append(',')
                .Append(F(a.Rating)).Append(',')
                .Append(F(a.BestRating)).Append(',')
                .Append(Csv(a.Rank)).Append(',')
                .Append(Csv(a.BestRank)).AppendLine();
        }
        return sb.ToString();
    }

    private static string BuildSkillsCsv(BalanceReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine("skillId,heroName,skillName,casts,castsPerMatch");
        foreach (var s in r.Skills)
        {
            sb.Append(s.SkillId).Append(',')
                .Append(Csv(s.HeroName)).Append(',')
                .Append(Csv(s.SkillName)).Append(',')
                .Append(s.Casts).Append(',')
                .Append(F(s.CastsPerMatch)).AppendLine();
        }
        return sb.ToString();
    }

    private static string BuildMatchesCsv(BalanceReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine("id,roomId,createdAt,playerA,playerB,winner,reason,rounds,killsA,killsB,deathsA,deathsB,adrA,adrB,ratingA,ratingB,eloA,eloB,eloDeltaA,eloDeltaB,picksA,picksB,bansA,bansB");
        foreach (var m in r.Matches)
        {
            sb.Append(m.Id).Append(',')
                .Append(Csv(m.RoomId)).Append(',')
                .Append(Csv(m.CreatedAt)).Append(',')
                .Append(Csv(m.PlayerA)).Append(',')
                .Append(Csv(m.PlayerB)).Append(',')
                .Append(Csv(m.Winner)).Append(',')
                .Append(Csv(m.Reason)).Append(',')
                .Append(m.Rounds).Append(',')
                .Append(m.KillsA).Append(',')
                .Append(m.KillsB).Append(',')
                .Append(m.DeathsA).Append(',')
                .Append(m.DeathsB).Append(',')
                .Append(F(m.AdrA)).Append(',')
                .Append(F(m.AdrB)).Append(',')
                .Append(F(m.RatingA)).Append(',')
                .Append(F(m.RatingB)).Append(',')
                .Append(m.EloA).Append(',')
                .Append(m.EloB).Append(',')
                .Append(m.EloDeltaA).Append(',')
                .Append(m.EloDeltaB).Append(',')
                .Append(Csv(m.PicksA)).Append(',')
                .Append(Csv(m.PicksB)).Append(',')
                .Append(Csv(m.BansA)).Append(',')
                .Append(Csv(m.BansB)).AppendLine();
        }
        return sb.ToString();
    }

    private static string F(double v) => v.ToString("0.####", Inv);
    private static double Percent(int value, int total) => total > 0 ? 100.0 * value / total : 0;

    private static string Csv(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        return value;
    }
}
