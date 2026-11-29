using System.Text.Json.Nodes;

namespace GZCTF.AntiCheat;

public sealed class AcAlertRow
{
    public long Id { get; set; }
    public int GameId { get; set; }
    public string Level { get; set; } = "yellow";
    public string Rule { get; set; } = "";
    public short SubjectType { get; set; }
    public int SubjectId { get; set; }
    public string? SubjectName { get; set; }
    public int ChallengeId { get; set; }
    public int Score { get; set; }
    public int HitCount { get; set; } = 1;
    public string Title { get; set; } = "";
    public JsonNode? Detail { get; set; }
    public JsonNode? Evidences { get; set; }
    public short Status { get; set; }
    public string? AckBy { get; set; }
    public string? AckAt { get; set; }
    public string? HandledBy { get; set; }
    public string? HandledAt { get; set; }
    public string? Action { get; set; }
    public string? Reason { get; set; }
    public string? Resolution { get; set; }
    public string RaisedAt { get; set; } = "";
    public string? LastHitAt { get; set; }
    public bool Quarantined { get; set; }
}

public sealed class AcQuarantineStatus
{
    public bool Quarantined { get; set; }
    public long? AlertId { get; set; }
    public string? Rule { get; set; }
    public string? Reason { get; set; }
    public string? TriggeredAt { get; set; }
    public string ContactHint { get; set; } = "";
}

public sealed class AcWhitelistRow
{
    public long Id { get; set; }
    public int GameId { get; set; }
    public string Kind { get; set; } = "";
    public string Target { get; set; } = "";
    public string? Note { get; set; }
    public string? CreatedBy { get; set; }
    public string CreatedAt { get; set; } = "";
}

public sealed record AcAlertPushDto(
    long Id,
    int GameId,
    string Level,
    string Rule,
    int SubjectId,
    string SubjectName,
    int Score,
    string Title,
    bool Quarantined,
    string RaisedAt);

public sealed record AcQuarantinePushDto(
    int GameId,
    bool Quarantined,
    long? AlertId,
    string? Rule,
    string? TriggeredAt,
    string ContactHint);

public sealed record AcWarningPushDto(
    int GameId,
    string Rule,
    string Title,
    string Message,
    string Timestamp);

public sealed record AcLimitCheckResult(bool Allowed, string? Message);

public static class AcRules
{
    public const string D01 = "D01";             // 跨队复用动态 flag
    public const string D01B = "D01b";           // 同一 flag 打不同题
    public const string D01C = "D01c";           // 静态题零交互直提
    public const string D01CFast = "D01c_fast";  // 静态题极速秒杀
    public const string D04 = "D04";             // 短时间高频错答
    public const string D05 = "D05";             // 疑似扫端口 / 命中蜜罐端口
}

public static class AcActions
{
    public const string Ignore = "ignore";
    public const string Warn = "warn";
    public const string Quarantine = "quarantine";
    public const string Release = "release";
    public const string Suspend = "suspend";
    public const string LockTeam = "lock_team";
    public const string MarkCheat = "mark_cheat";
    public const string LockUser = "lock_user";
    public const string Restore = "restore";

    public static readonly string[] All =
    [
        Ignore, Warn, Quarantine, Release, Suspend, LockTeam, MarkCheat, LockUser, Restore
    ];
}

public static class AcSubjects
{
    public const short Team = 1;
    public const short User = 2;
}
