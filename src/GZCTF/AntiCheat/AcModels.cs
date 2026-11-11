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
    public int Score { get; set; }
    public string Title { get; set; } = "";
    public JsonNode? Detail { get; set; }
    public short Status { get; set; }
    public string? AckBy { get; set; }
    public string? AckAt { get; set; }
    public string? HandledBy { get; set; }
    public string? HandledAt { get; set; }
    public string? Action { get; set; }
    public string? Reason { get; set; }
    public string? Resolution { get; set; }
    public string RaisedAt { get; set; } = "";
}

public static class AcRules
{
    public const string D01 = "D01";   // 跨队复用动态 flag
    public const string D01B = "D01b"; // 同一 flag 打不同题
    public const string D01C = "D01c"; // 静态题零交互直提
    public const string D04 = "D04";   // 短时间高频错答
}

public static class AcActions
{
    public const string Ignore = "ignore";
    public const string Warn = "warn";
    public const string Suspend = "suspend";
    public const string LockTeam = "lock_team";
    public const string MarkCheat = "mark_cheat";
    public const string LockUser = "lock_user";
    public const string Restore = "restore";

    public static readonly string[] All = [Ignore, Warn, Suspend, LockTeam, MarkCheat, LockUser, Restore];
}

public static class AcSubjects
{
    public const short Team = 1;
    public const short User = 2;
}
