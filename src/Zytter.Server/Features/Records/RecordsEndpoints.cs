using Microsoft.EntityFrameworkCore;
using Zytter.Server.Auth;
using Zytter.Server.Persistence;

namespace Zytter.Server.Features.Records;

/// <summary>客户端结算/历史战绩展示用 DTO（camelCase JSON）。</summary>
public sealed record MatchRecordDto(
    long Id, DateTime CreatedAt, Guid RoomId, string Reason, int Rounds,
    long? P1Id, string P1Name, long? P2Id, string P2Name, long? WinnerId,
    int P1Elo, int P2Elo, int P1EloDelta, int P2EloDelta,
    double P1Rating, double P2Rating, double P1RatingAfter, double P2RatingAfter,
    int P1Kills, int P1Deaths, int P2Kills, int P2Deaths,
    double P1Adr, double P2Adr,
    int P1Placements, int P2Placements,
    int[] P1Picks, int[] P2Picks, int[] P1Bans, int[] P2Bans,
    string ServerName, string HostIp);

public static class RecordsEndpoints
{
    public static void MapRecordEndpoints(this WebApplication app)
    {
        // 本人历史战绩（原版 Records 左侧列表 + 详情所需全部字段）
        app.MapGet("/records/mine", async (string token, IDbContextFactory<AppDbContext> factory, TokenService tokens) =>
        {
            long? accountId = tokens.Validate(token);
            if (accountId is null) return Results.Unauthorized();

            await using var db = await factory.CreateDbContextAsync();
            long id = accountId.Value;
            var records = await db.MatchRecords
                .Where(r => r.PlayerAAccountId == id || r.PlayerBAccountId == id
                            || (r.PlayerAAccountId == null && (r.WinnerAccountId == id || r.LoserAccountId == id)))
                .OrderByDescending(r => r.Id)
                .Take(100)
                .ToListAsync();
            return Results.Ok(records.Select(ToDto).ToList());
        });

        // 按房间号读取结算记录（战斗结束后的结算界面轮询）
        app.MapGet("/records/room/{roomId:guid}", async (Guid roomId, string token, IDbContextFactory<AppDbContext> factory, TokenService tokens) =>
        {
            long? accountId = tokens.Validate(token);
            if (accountId is null) return Results.Unauthorized();

            await using var db = await factory.CreateDbContextAsync();
            var record = await db.MatchRecords.AsNoTracking()
                .Where(r => r.RoomId == roomId)
                .OrderByDescending(r => r.Id)
                .FirstOrDefaultAsync();
            if (record is null) return Results.NotFound();

            long id = accountId.Value;
            bool participant = record.PlayerAAccountId == id || record.PlayerBAccountId == id
                               || record.WinnerAccountId == id || record.LoserAccountId == id;
            if (!participant) return Results.StatusCode(StatusCodes.Status403Forbidden);

            return Results.Ok(ToDto(record));
        });
    }

    private static MatchRecordDto ToDto(MatchRecord r)
    {
        bool legacy = r.PlayerAAccountId is null && r.PlayerBAccountId is null && r.WinnerAccountId is not null;
        long? p1Id = legacy ? r.WinnerAccountId : r.PlayerAAccountId;
        long? p2Id = legacy ? r.LoserAccountId : r.PlayerBAccountId;
        string p1Name = string.IsNullOrEmpty(r.PlayerAName) ? (p1Id?.ToString() ?? "玩家A") : r.PlayerAName;
        string p2Name = string.IsNullOrEmpty(r.PlayerBName) ? (p2Id?.ToString() ?? "玩家B") : r.PlayerBName;

        return new MatchRecordDto(
            r.Id, r.CreatedAt, r.RoomId, r.Reason, r.Rounds,
            p1Id, p1Name, p2Id, p2Name, r.WinnerAccountId,
            r.EloA, r.EloB, r.EloDeltaA, r.EloDeltaB,
            r.RatingA, r.RatingB, r.RatingAfterA, r.RatingAfterB,
            r.KillsA, r.DeathsA, r.KillsB, r.DeathsB,
            r.AdrA, r.AdrB,
            r.PlacementsLeftA, r.PlacementsLeftB,
            ParseIds(r.PicksA), ParseIds(r.PicksB), ParseIds(r.BansA), ParseIds(r.BansB),
            r.ServerName, r.HostIp);
    }

    private static int[] ParseIds(string csv) =>
        string.IsNullOrWhiteSpace(csv)
            ? Array.Empty<int>()
            : csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => int.TryParse(s, out int v) ? v : 0)
                .ToArray();
}
