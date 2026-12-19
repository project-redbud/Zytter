using Microsoft.EntityFrameworkCore;
using Zytter.Core.Data;
using Zytter.Server.Persistence;

namespace Zytter.Server.Features.Records;

/// <summary>英雄统计条目（原版 herorating 的只读视图，比率为 2 位小数比例，如 0.67 = 67%）。</summary>
public sealed record HeroStatDto(
    int HeroId, int Play, int Ban, int Pick, int Win,
    double BanRate, double PickRate, double WinRate);

/// <summary>英雄统计响应：Matches=计入统计的对局场数；Heroes 按英雄 ID 排序（含未出场英雄的 0 行）。</summary>
public sealed record HeroStatsDto(int Matches, HeroStatDto[] Heroes);

public static class HeroStatsEndpoints
{
    public static void MapHeroStatsEndpoints(this WebApplication app)
    {
        // 英雄数据统计（复刻原版 HeroesList「英雄数据」/ Dao.getHeroRate）：
        // 只统计已结算的非 AI 对局；比率为 ban/play、pick/play、win/pick，四舍五入保留 2 位
        app.MapGet("/heroes/stats", async (IDbContextFactory<AppDbContext> factory) =>
        {
            await using var db = await factory.CreateDbContextAsync();
            var catalog = GameDataCatalog.LoadDefault();
            var rows = await db.HeroRatings.AsNoTracking().ToDictionaryAsync(r => r.HeroId);
            int matches = rows.Count == 0 ? 0 : rows.Values.Max(r => r.Play);

            var heroes = catalog.Heroes.Values
                .OrderBy(h => h.Id)
                .Select(h =>
                {
                    rows.TryGetValue(h.Id, out var s);
                    int play = s?.Play ?? 0;
                    int ban = s?.Ban ?? 0;
                    int pick = s?.Pick ?? 0;
                    int win = s?.Win ?? 0;
                    return new HeroStatDto(
                        h.Id, play, ban, pick, win,
                        play > 0 ? Round2((double)ban / play) : 0,
                        play > 0 ? Round2((double)pick / play) : 0,
                        pick > 0 ? Round2((double)win / pick) : 0);
                })
                .ToArray();

            return Results.Ok(new HeroStatsDto(matches, heroes));
        });
    }

    private static double Round2(double value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
