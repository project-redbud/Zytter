using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Zytter.Server.Auth;
using Zytter.Server.Features.Accounts;
using Zytter.Core.Ai;
using Zytter.Server.Features.Battle;
using Zytter.Server.Features.Drafting;
using Zytter.Server.Features.Matchmaking;
using Zytter.Server.Features.Records;
using Zytter.Server.Features.Season;
using Zytter.Server.Hubs;
using Zytter.Server.Persistence;

var builder = WebApplication.CreateBuilder(args);

// 持久化：SQLite + EF Core（工厂模式，服务自行管理生命周期）
builder.Services.AddDbContextFactory<AppDbContext>(options =>
    options.UseSqlite(builder.Configuration.GetConnectionString("zytter")));

// 领域服务
builder.Services.AddSingleton<TokenService>();
builder.Services.AddSingleton<AccountService>();
builder.Services.AddSingleton<Matchmaker>();
builder.Services.AddSingleton<MatchConfirmRegistry>();
builder.Services.AddSingleton<MatchConfirmHost>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MatchConfirmHost>());
builder.Services.AddSingleton<BattleRegistry>();
builder.Services.AddSingleton<DraftRegistry>();
builder.Services.AddSingleton<MatchRecorder>();
builder.Services.AddSingleton<AiDriver>();
builder.Services.AddHostedService<BattleLoopHost>();
// DraftLoopHost 既是被 Hub 注入的服务，也是后台循环
builder.Services.AddSingleton<DraftLoopHost>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<DraftLoopHost>());

// SignalR（JSON 协议，camelCase；Core 事件带 $type 多态判别）
builder.Services.AddSignalR(options =>
{
    // 更快发现掉线客户端/服务器：服务端每 5 秒心跳，15 秒无响应判定客户端超时
    options.KeepAliveInterval = TimeSpan.FromSeconds(5);
    options.ClientTimeoutInterval = TimeSpan.FromSeconds(15);
    options.HandshakeTimeout = TimeSpan.FromSeconds(10);
    // 不向客户端暴露内部异常细节；业务提示统一用 HubException（其消息会原样下发）
    options.EnableDetailedErrors = false;
})
    .AddJsonProtocol(options =>
    {
        options.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    });

builder.Services.AddHealthChecks();

var app = builder.Build();

// 启动时迁移数据库（自托管场景零手工步骤），并确保站点配置单行记录存在
await using (var scope = app.Services.CreateAsyncScope())
{
    var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
    await using var db = await factory.CreateDbContextAsync();
    await db.Database.MigrateAsync();
    if (!await db.SiteConfigs.AnyAsync(c => c.Id == SiteConfig.SingletonId))
    {
        var site = new SiteConfig();
        if (!string.IsNullOrWhiteSpace(builder.Configuration["Site:HomeTitle"])) site.HomeTitle = builder.Configuration["Site:HomeTitle"]!;
        if (!string.IsNullOrWhiteSpace(builder.Configuration["Site:BoardTitle"])) site.BoardTitle = builder.Configuration["Site:BoardTitle"]!;
        if (!string.IsNullOrWhiteSpace(builder.Configuration["Site:SeasonName"])) site.SeasonName = builder.Configuration["Site:SeasonName"]!;
        if (DateOnly.TryParse(builder.Configuration["Site:SeasonStart"], out var start)) site.SeasonStart = start;
        if (DateOnly.TryParse(builder.Configuration["Site:SeasonEnd"], out var end)) site.SeasonEnd = end;
        db.SiteConfigs.Add(site);
        await db.SaveChangesAsync();
    }
}

app.MapHealthChecks("/health");
app.MapRecordEndpoints();
app.MapHeroStatsEndpoints();

// 英雄统计首次启用：HeroRatings 为空时用历史 MatchRecords 回填（幂等）
await app.Services.GetRequiredService<MatchRecorder>().BackfillHeroStatsIfEmptyAsync();

// 服务器与站点信息：首页大标题 / 赛季排行标题 / 赛季名称与起止日期均从数据库 SiteConfigs 实时读取（单行 Id=1）
app.MapGet("/info", async (IDbContextFactory<AppDbContext> factory) =>
{
    await using var db = await factory.CreateDbContextAsync();
    var site = await db.SiteConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == SiteConfig.SingletonId)
               ?? new SiteConfig();
    return Results.Ok(new
    {
        Name = "红芽计划 · 学园激斗事件簿",
        Version = "2.0-remake",
        HomeTitle = site.HomeTitle,
        BoardTitle = site.BoardTitle,
        SeasonName = site.SeasonName,
        SeasonStart = site.SeasonStart.ToString("yyyy-MM-dd"),
        SeasonEnd = site.SeasonEnd.ToString("yyyy-MM-dd"),
        SeasonTime = $"{FormatSeasonDate(site.SeasonStart)}至{FormatSeasonDate(site.SeasonEnd)}",
    });
});

// 赛季日期中文展示：2026-12-01 -> 2026年12月1日
static string FormatSeasonDate(DateOnly d) => $"{d.Year}年{d.Month}月{d.Day}日";

app.MapHub<LobbyHub>("/hubs/lobby");
app.MapHub<BattleHub>("/hubs/battle");
app.MapHub<ChatHub>("/hubs/chat");

// 战绩查询（MVP：最近 10 场；后续接入客户端战绩界面与鉴权）
app.MapGet("/records/latest", async (IDbContextFactory<AppDbContext> factory) =>
{
    await using var db = await factory.CreateDbContextAsync();
    var records = await db.MatchRecords
        .OrderByDescending(r => r.Id)
        .Take(10)
        .Select(r => new
        {
            r.Id,
            r.CreatedAt,
            r.WinnerAccountId,
            r.LoserAccountId,
            r.Rounds,
            r.WinnerKills,
            r.LoserKills,
            r.Reason,
        })
        .ToListAsync();
    return Results.Ok(records);
});

// 赛季天梯排行：TOP1~10 + 候补委员（未定级者排最后；其 Elo 不对外显示，EloText 返回「定级赛」）
app.MapGet("/season/top", async (IDbContextFactory<AppDbContext> factory) =>
{
    await using var db = await factory.CreateDbContextAsync();
    var accounts = await db.Accounts.ToListAsync();

    var ranked = accounts
        .Select(a => new
        {
            a.Username,
            a.Elo,
            a.Wins,
            a.Losses,
            a.PlacementsLeft,
            Rank = SeasonCalculator.RankFor(a.Elo, a.PlacementsLeft),
            Games = a.Wins + a.Losses,
            WinRate = a.Wins + a.Losses > 0 ? (double)a.Wins / (a.Wins + a.Losses) : 0,
            Placed = SeasonCalculator.IsPlaced(a.PlacementsLeft),
        })
        .OrderByDescending(x => x.Placed)
        .ThenByDescending(x => x.Elo)
        .ToList();

    var top = ranked.Take(10)
        .Select((x, i) => new
        {
            Position = $"TOP{i + 1}",
            x.Username,
            x.Elo,
            EloText = x.Placed ? x.Elo.ToString() : "定级赛",
            x.Rank,
            x.Games,
            x.Wins,
            WinRate = Math.Round(x.WinRate * 100, 1),
        })
        .ToList();
    var reserve = ranked.Skip(10).Take(1)
        .Select(x => new
        {
            Position = "候补委员",
            x.Username,
            x.Elo,
            EloText = x.Placed ? x.Elo.ToString() : "定级赛",
            x.Rank,
            x.Games,
            x.Wins,
            WinRate = Math.Round(x.WinRate * 100, 1),
        })
        .ToList();

    return Results.Ok(new { Top = top, Reserve = reserve });
});

// 本人赛季数据（Elo/Best/Rank/场次/胜率）
app.MapGet("/season/me", async (string token, IDbContextFactory<AppDbContext> factory, TokenService tokens) =>
{
    long? accountId = tokens.Validate(token);
    if (accountId is null) return Results.Unauthorized();
    await using var db = await factory.CreateDbContextAsync();
    var a = await db.Accounts.FindAsync(accountId.Value);
    if (a is null) return Results.NotFound();

    int games = a.Wins + a.Losses;
    double winRate = games > 0 ? (double)a.Wins / games : 0;
    return Results.Ok(new
    {
        Id = a.Id,
        a.Username,
        a.Elo,
        a.BestElo,
        Rank = SeasonCalculator.RankFor(a.Elo, a.PlacementsLeft),
        a.PlacementsLeft,
        a.Wins,
        a.Losses,
        Games = games,
        WinRate = Math.Round(winRate * 100, 1),
        // 当前平均技术评分（本赛季累计）与历史最高
        Rating = Math.Round(a.Rating, 2),
        BestRating = Math.Round(a.BestRating, 2),
        RatingGames = a.RatingGames,
    });
});

app.Run();
