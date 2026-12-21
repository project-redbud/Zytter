namespace Zytter.Client;

// 与服务端 Hubs/Dtos.cs 的 JSON 形状一致的客户端 DTO（camelCase 由协议约定）

public sealed record AuthResult(bool Success, string? Error = null, string? Token = null, long? AccountId = null, string? Username = null);

public sealed record EnqueueMatchRequest(string Token, int[] Roster);

public sealed record MatchFoundDto(Guid RoomId, string Side, string OpponentName, long OpponentId, int[] Roster);

/// <summary>双方均接受比赛 → 进入禁选。</summary>
public sealed record MatchConfirmedDto(Guid RoomId);

/// <summary>任一放弃/超时 → 整体取消比赛，双方返回主界面。</summary>
public sealed record MatchCancelledDto(Guid RoomId, string Reason);

public sealed record JoinBattleRequest(Guid RoomId, string Token);

/// <summary>BP 记录条目（对局日志从禁选阶段开始记录）：Kind=ban/pick，HeroId=0 表示弃权。</summary>
public sealed record DraftLogEntry(string Kind, string Side, int HeroId);

public sealed record BattleSnapshotDto(
    Guid RoomId, string Side, int Round, int RoundLimit, string Phase,
    double PhaseRemainingSeconds, string[] TeamA, string[] TeamB, int[] RosterA, int[] RosterB,
    string MyHeroName, int MyHeroId, int MyHp, int MyMaxHp, int MyMp, int MyMaxMp,
    string EnemyHeroName, int EnemyHeroId, int EnemyHp, int EnemyMaxHp, int EnemyMp, int EnemyMaxMp,
    long LastSeq, bool MyAutoPlay = false, DraftLogEntry[]? DraftLog = null);

public sealed record ActionDto(string Kind, string? Slot = null, int? ItemId = null, bool ChainQ = false);

/// <summary>聊天消息（ChatHub 广播）。</summary>
public sealed record ChatMessageDto(string Sender, string Text);

/// <summary>英雄统计（GET /heroes/stats，复刻原版 herorating）：比率为 0~1 比例（已保留 2 位小数）。</summary>
public sealed record HeroStatDto(
    int HeroId, int Play, int Ban, int Pick, int Win,
    double BanRate, double PickRate, double WinRate);

/// <summary>英雄统计响应：Matches=计入统计的总对局数；Heroes 含全部英雄（未出场为 0）。</summary>
public sealed record HeroStatsDto(int Matches, HeroStatDto[] Heroes);

/// <summary>账号当前进行中的对局/禁选（LobbyHub.GetActiveGame）：Kind = draft / battle / 空串。</summary>
public sealed record ActiveGameDto(string Kind, Guid RoomId, string Side);
