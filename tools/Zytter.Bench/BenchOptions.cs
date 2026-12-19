namespace Zytter.Bench;

/// <summary>AI 平衡性测试脚本的命令行参数。</summary>
public sealed record BenchOptions
{
    public const string DefaultPrefix = "ai";
    public const string DefaultPassword = "zytter-ai-2026";

    public int Accounts { get; init; } = 10;
    public int Matches { get; init; } = 1000;
    public string DbPath { get; init; } = "bench-data/zytter-bench.db";
    public string OutputDir { get; init; } = "bench-data/reports";
    public int Seed { get; init; } = 20261220;
    public string AccountPrefix { get; init; } = DefaultPrefix;
    public string Password { get; init; } = DefaultPassword;
    public bool Fresh { get; init; }
    public bool Verbose { get; init; }
    public bool ShowHelp { get; init; }

    public static string HelpText =>
        """
        Zytter AI 平衡性测试脚本（进程内无头模拟：权威禁选 + 战斗引擎 + 真实账号与战绩落库）
        
        用法：
          dotnet run --project tools/Zytter.Bench -c Release -- [选项]
        或双击根目录 bench-ai.bat（等同 --accounts 10 --matches 1000）。
        
        选项：
          --accounts <N>    参与对战的账号数（默认 10，必须为 >=2 的偶数）
          --matches <M>     总对局数（默认 1000）
          --db <path>       SQLite 数据库文件（默认 bench-data/zytter-bench.db）
                            请勿与正在运行的服务器共用同一个库文件，避免锁冲突
          --out <dir>       报告输出目录（默认 bench-data/reports）
          --seed <int>      随机种子（默认 20261220；同种子且同初始状态下可复现）
          --prefix <name>   账号名前缀（默认 ai → ai01..ai10；最长 16 字符）
          --password <pwd>  测试账号口令（已存在账号需口令一致；默认 zytter-ai-2026）
          --fresh           启动前删除 --db 指定的旧基准库，重建全新实验环境
          --verbose         输出结算等详细日志
          --help            显示本帮助
        
        说明：
          * 每个账号默认使用独立 AI 决策（AiDriver + AiBrain + AiDraftStrategy），
            与服务器人机练习使用同一套逻辑；双方都是真实账号，因此对局会写入
            MatchRecords、更新账号胜负/Elo/Rating，并累计 HeroRatings。
          * 报告包含：总览、账号榜、英雄 BP/原始胜率/去先手偏差校正胜率、场上表现、技能释放次数、
            逐场对局 CSV。判定列为基于 95% 置信区间的启发式提示，平衡调整仍需结合版本意图。
        """;

    public static BenchOptions Parse(string[] args)
    {
        var o = new BenchOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            string? inline = null;
            if (arg.StartsWith("--", StringComparison.Ordinal) && arg.Contains('='))
            {
                int eq = arg.IndexOf('=');
                inline = arg[(eq + 1)..];
                arg = arg[..eq];
            }

            string Next(string name)
            {
                if (inline is not null) return inline;
                if (i + 1 >= args.Length) throw new ArgumentException($"选项 {name} 缺少参数值");
                return args[++i];
            }

            switch (arg.ToLowerInvariant())
            {
                case "--accounts":
                    o = o with { Accounts = ParseInt("--accounts", Next(arg), min: 2) };
                    break;
                case "--matches":
                    o = o with { Matches = ParseInt("--matches", Next(arg), min: 1) };
                    break;
                case "--db":
                    o = o with { DbPath = NormalizeDbPath(Next(arg)) };
                    break;
                case "--out":
                    o = o with { OutputDir = Path.GetFullPath(Next(arg)) };
                    break;
                case "--seed":
                    {
                        string raw = Next(arg);
                        if (!int.TryParse(raw, out int seed))
                            throw new ArgumentException($"--seed 需要整数，收到：{raw}");
                        o = o with { Seed = seed };
                    }
                    break;
                case "--prefix":
                    o = o with { AccountPrefix = Next(arg).Trim() };
                    break;
                case "--password":
                    o = o with { Password = Next(arg) };
                    break;
                case "--fresh":
                    o = o with { Fresh = true };
                    break;
                case "--verbose":
                    o = o with { Verbose = true };
                    break;
                case "--help":
                case "-h":
                case "/?":
                    o = o with { ShowHelp = true };
                    break;
                default:
                    throw new ArgumentException($"未知选项：{arg}（使用 --help 查看用法）");
            }
        }

        if (o.ShowHelp) return o;

        o = o with
        {
            DbPath = Path.GetFullPath(o.DbPath),
            OutputDir = Path.GetFullPath(o.OutputDir),
        };

        if (o.Accounts % 2 != 0)
            throw new ArgumentException("--accounts 必须为偶数（每局 1v1 配对；10 个账号同时开 5 桌）");
        if (string.IsNullOrWhiteSpace(o.AccountPrefix))
            throw new ArgumentException("--prefix 不能为空");
        int nameWidth = Math.Max(2, o.Accounts.ToString().Length);
        string longestName = o.AccountPrefix + o.Accounts.ToString(new string('0', nameWidth));
        if (longestName.Length > 16)
            throw new ArgumentException($"账号名 {longestName} 超过 16 字符上限，请缩短 --prefix");
        if (string.IsNullOrEmpty(o.Password) || o.Password.Length < 6)
            throw new ArgumentException("--password 至少 6 位");

        return o;
    }

    /// <summary>账号编号：前缀 + 至少两位序号（ai01、ai02…）。</summary>
    public string AccountName(int index)
    {
        int width = Math.Max(2, Accounts.ToString().Length);
        return AccountPrefix + index.ToString(new string('0', width));
    }

    public static string NormalizeDbPath(string raw)
    {
        string s = raw.Trim();
        if (s.StartsWith("Data Source=", StringComparison.OrdinalIgnoreCase))
        {
            s = s["Data Source=".Length..].Trim();
            int semi = s.IndexOf(';');
            if (semi >= 0) s = s[..semi];
        }
        if (string.IsNullOrWhiteSpace(s)) throw new ArgumentException("--db 路径不能为空");
        return s;
    }

    private static int ParseInt(string name, string raw, int min)
    {
        if (!int.TryParse(raw, out int v) || v < min)
            throw new ArgumentException($"{name} 需要 >= {min} 的整数，收到：{raw}");
        return v;
    }
}
