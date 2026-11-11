using System.Text.Json.Nodes;
using GZCTF.Models.Data;
using GZCTF.Utils;
using Microsoft.EntityFrameworkCore;

namespace GZCTF.AntiCheat;

/// <summary>
/// 处置执行。所有动作都先抓 before_state 写进 ac.action，可回滚。
/// </summary>
public sealed class AcEnforcement(AppDbContext db, AcStore store)
{
    public async Task<AcAlertRow?> GetAsync(long id, CancellationToken token = default)
    {
        var rows = await store.QueryAsync("""
                                          SELECT id, game_id, level, rule, subject_type, subject_id, subject_name, score, title,
                                                 detail::text, status, ack_by, ack_at::text, handled_by, handled_at::text,
                                                 action, reason, resolution, raised_at::text
                                          FROM ac.alert WHERE id = @id
                                          """, Map, token, ("id", id));
        return rows.FirstOrDefault();
    }

    public async Task<List<AcAlertRow>> QueryAsync(int gameId, short? status, int limit,
        CancellationToken token = default)
    {
        var sql = """
                  SELECT id, game_id, level, rule, subject_type, subject_id, subject_name, score, title,
                         detail::text, status, ack_by, ack_at::text, handled_by, handled_at::text,
                         action, reason, resolution, raised_at::text
                  FROM ac.alert
                  WHERE game_id = @g
                  """;
        var args = new List<(string, object?)> { ("g", gameId) };
        if (status is { } st)
        {
            sql += " AND status = @s";
            args.Add(("s", st));
        }

        sql += " ORDER BY (status = 0) DESC, raised_at DESC LIMIT @l";
        args.Add(("l", limit));

        return await store.QueryAsync(sql, Map, token, args.ToArray());
    }

    private static AcAlertRow Map(Npgsql.NpgsqlDataReader r) => new()
    {
        Id = r.GetInt64(0),
        GameId = r.GetInt32(1),
        Level = r.GetString(2),
        Rule = r.GetString(3),
        SubjectType = r.GetInt16(4),
        SubjectId = r.GetInt32(5),
        SubjectName = r.IsDBNull(6) ? null : r.GetString(6),
        Score = r.GetInt32(7),
        Title = r.GetString(8),
        Detail = JsonNode.Parse(r.GetString(9)),
        Status = r.GetInt16(10),
        AckBy = r.IsDBNull(11) ? null : r.GetString(11),
        AckAt = r.IsDBNull(12) ? null : r.GetString(12),
        HandledBy = r.IsDBNull(13) ? null : r.GetString(13),
        HandledAt = r.IsDBNull(14) ? null : r.GetString(14),
        Action = r.IsDBNull(15) ? null : r.GetString(15),
        Reason = r.IsDBNull(16) ? null : r.GetString(16),
        Resolution = r.IsDBNull(17) ? null : r.GetString(17),
        RaisedAt = r.GetString(18)
    };

    /// <summary>抢单：谁先点开谁拿走，避免两个管理员同时处置。</summary>
    public async Task<bool> AckAsync(long alertId, string actor, CancellationToken token = default)
    {
        var n = await store.ExecAsync("""
                                      UPDATE ac.alert SET ack_by = @a, ack_at = now(), updated_at = now()
                                      WHERE id = @id AND status = 0 AND (ack_by IS NULL OR ack_by = @a)
                                      """, token, ("id", alertId), ("a", actor));
        return n > 0;
    }

    public async Task<string> HandleAsync(long alertId, string action, string reason, string actor,
        Guid? userId = null, CancellationToken token = default)
    {
        if (!AcActions.All.Contains(action))
            throw new ArgumentException($"unknown action: {action}", nameof(action));

        var alert = await GetAsync(alertId, token) ?? throw new InvalidOperationException("alert not found");
        var before = new JsonObject();
        var gameId = alert.GameId;
        var teamId = alert.SubjectId;
        string? lockedAccount = null;

        var parts = await db.Participations
            .Where(p => p.GameId == gameId && p.TeamId == teamId)
            .ToListAsync(token);

        // restore 撤销的是「这条告警当初那个动作」，按 ac.action 里的 before_state 回滚
        var undo = action == AcActions.Restore;
        var target = undo ? alert.Action ?? "" : action;

        if (undo)
        {
            before["participations"] = new JsonArray(parts
                .Select(p => (JsonNode)new JsonObject { ["id"] = p.Id, ["status"] = (int)p.Status })
                .ToArray());
            await UndoAsync(alertId, teamId, token);
        }
        else if (target == AcActions.Suspend)
        {
            before["participations"] = new JsonArray(parts
                .Select(p => (JsonNode)new JsonObject { ["id"] = p.Id, ["status"] = (int)p.Status })
                .ToArray());

            foreach (var p in parts)
                p.Status = ParticipationStatus.Suspended;
        }
        else if (target == AcActions.LockTeam)
        {
            var team = await db.Teams.FirstOrDefaultAsync(t => t.Id == teamId, token);
            if (team is not null)
            {
                before["team_locked"] = team.Locked;
                team.Locked = true;
            }
        }
        else if (target == AcActions.LockUser)
        {
            var who = userId
                      ?? (alert.Detail?["user_id"]?.GetValue<Guid?>());
            if (who is { } uid)
            {
                var user = await db.Users.FirstOrDefaultAsync(u => u.Id == uid, token);
                if (user is not null)
                {
                    before["users"] = new JsonArray(new JsonObject
                    {
                        ["id"] = user.Id.ToString(),
                        ["lockout_end"] = user.LockoutEnd?.ToString("O")
                    });
                    user.LockoutEnd = DateTimeOffset.UtcNow.AddYears(100);
                    user.LockoutEnabled = true;
                    lockedAccount = user.UserName ?? uid.ToString();
                }
            }
        }
        else if (target == AcActions.MarkCheat)
        {
            var sid = alert.Detail?["submission_id"]?.GetValue<int>();
            if (sid is { } subId)
            {
                var sub = await db.Submissions.FirstOrDefaultAsync(s => s.Id == subId, token);
                if (sub is not null)
                {
                    before["submission"] = new JsonObject { ["id"] = sub.Id, ["status"] = (int)sub.Status };
                    sub.Status = AnswerResult.CheatDetected;
                }
            }
        }

        await db.SaveChangesAsync(token);

        var resolution = BuildResolution(alert, action, reason, lockedAccount);
        var after = new JsonObject { ["action"] = action, ["reason"] = reason };

        await store.ExecAsync("""
                              INSERT INTO ac.action (alert_id, actor, action, before_state, after_state)
                              VALUES (@id, @a, @act, @b::jsonb, @af::jsonb)
                              """, token,
            ("id", alertId), ("a", actor), ("act", action),
            ("b", before.ToJsonString()), ("af", after.ToJsonString()));

        await store.ExecAsync("""
                              UPDATE ac.alert
                              SET status = @st, handled_by = @a, handled_at = now(), action = @act,
                                  reason = @r, resolution = @res, updated_at = now()
                              WHERE id = @id AND (status = 0 OR @act = 'restore')
                              """, token,
            ("st", action == AcActions.Restore ? (short)0 : (short)2),
            ("id", alertId), ("a", actor), ("act", action), ("r", reason), ("res", resolution));

        return resolution;
    }

    /// <summary>按 ac.action.before_state 回滚一次处置。</summary>
    private async Task UndoAsync(long alertId, int teamId, CancellationToken token)
    {
        var raw = await store.ScalarAsync<string>("""
                                                  SELECT before_state::text FROM ac.action
                                                  WHERE alert_id = @id AND action <> 'restore'
                                                  ORDER BY id DESC LIMIT 1
                                                  """, token, ("id", alertId));

        if (string.IsNullOrWhiteSpace(raw) || JsonNode.Parse(raw) is not JsonObject state)
            return;

        if (state["participations"] is JsonArray arr)
        {
            var want = new Dictionary<int, ParticipationStatus>();
            foreach (var item in arr)
            {
                if (item?["id"] is not JsonNode idNode || item["status"] is not JsonNode stNode)
                    continue;
                want[idNode.GetValue<int>()] = (ParticipationStatus)stNode.GetValue<int>();
            }

            if (want.Count > 0)
            {
                var ids = want.Keys.ToList();
                var rows = await db.Participations.Where(p => ids.Contains(p.Id)).ToListAsync(token);
                foreach (var p in rows)
                    if (want.TryGetValue(p.Id, out var prev))
                        p.Status = prev;
            }
        }

        if (state["team_locked"] is JsonNode locked)
        {
            var team = await db.Teams.FirstOrDefaultAsync(t => t.Id == teamId, token);
            if (team is not null)
                team.Locked = locked.GetValue<bool>();
        }

        if (state["users"] is JsonArray users)
        {
            foreach (var item in users)
            {
                if (item?["id"] is not JsonNode idNode)
                    continue;
                var uid = Guid.Parse(idNode.GetValue<string>());
                var user = await db.Users.FirstOrDefaultAsync(u => u.Id == uid, token);
                if (user is null)
                    continue;
                var lockEnd = item["lockout_end"]?.GetValue<string>();
                user.LockoutEnd = string.IsNullOrEmpty(lockEnd) ? null : DateTimeOffset.Parse(lockEnd);
            }
        }

        if (state["submission"] is JsonObject subState && subState["id"] is JsonNode sidNode &&
            subState["status"] is JsonNode subStatusNode)
        {
            var sid = sidNode.GetValue<int>();
            var sub = await db.Submissions.FirstOrDefaultAsync(s => s.Id == sid, token);
            if (sub is not null)
                sub.Status = (AnswerResult)subStatusNode.GetValue<int>();
        }
    }

    /// <summary>告警展开：涉案队伍成员、该题提交记录、交互埋点。</summary>
    public async Task<JsonNode> LogsAsync(long alertId, CancellationToken token = default)
    {
        var alert = await GetAsync(alertId, token) ?? throw new InvalidOperationException("alert not found");
        var gameId = alert.GameId;
        var teamId = alert.SubjectId;
        var challengeId = alert.Detail?["challenge_id"]?.GetValue<int>() ?? 0;
        var sourceTeamId = alert.Detail?["source_team_id"]?.GetValue<int>() ?? 0;
        var sourceTeam = alert.Detail?["source_team"]?.GetValue<string>() ?? "";

        var members = await store.QueryAsync("""
                                             SELECT u."Id"::text, COALESCE(u."UserName", ''), COALESCE(host(u."IP"), ''),
                                                    COALESCE(u."LockoutEnd"::text, ''),
                                                    (SELECT count(*) FROM "Submissions" s
                                                     WHERE s."UserId" = u."Id" AND s."GameId" = @g)::int
                                             FROM "TeamUserInfo" tu
                                             JOIN "AspNetUsers" u ON u."Id" = tu."MembersId"
                                             WHERE tu."TeamsId" = @t
                                             """,
            r => new JsonObject
            {
                ["user_id"] = r.GetString(0),
                ["user_name"] = r.GetString(1),
                ["ip"] = r.GetString(2),
                ["lockout_end"] = r.GetString(3),
                ["submissions"] = r.GetInt32(4),
                ["banned"] = r.GetString(3).Length > 0 &&
                             DateTimeOffset.TryParse(r.GetString(3), out var until) &&
                             until > DateTimeOffset.UtcNow
            }, token, ("g", gameId), ("t", teamId));

        var submissions = await store.QueryAsync("""
                                                 SELECT s."Id", s."SubmitTimeUtc"::text, COALESCE(u."UserName", ''),
                                                        COALESCE(host(u."IP"), ''), s."Answer", s."Status"::text,
                                                        COALESCE(gc."Title", ''), s."TeamId", COALESCE(t."Name", '')
                                                 FROM "Submissions" s
                                                 LEFT JOIN "AspNetUsers" u ON u."Id" = s."UserId"
                                                 LEFT JOIN "GameChallenges" gc ON gc."Id" = s."ChallengeId"
                                                 LEFT JOIN "Teams" t ON t."Id" = s."TeamId"
                                                 WHERE s."GameId" = @g
                                                   AND (s."TeamId" = @t OR (@st > 0 AND s."TeamId" = @st))
                                                   AND (@c = 0 OR s."ChallengeId" = @c)
                                                 ORDER BY s."SubmitTimeUtc" DESC LIMIT 100
                                                 """,
            r => new JsonObject
            {
                ["id"] = r.GetInt32(0),
                ["ts"] = r.GetString(1),
                ["user"] = r.GetString(2),
                ["ip"] = r.GetString(3),
                ["answer"] = r.GetString(4),
                ["status"] = r.GetString(5),
                ["challenge"] = r.GetString(6),
                ["team_id"] = r.GetInt32(7),
                ["team"] = r.GetString(8)
            }, token, ("g", gameId), ("t", teamId), ("c", challengeId), ("st", sourceTeamId));

        JsonArray sourceMembers = [];
        if (sourceTeamId > 0 && sourceTeamId != teamId)
            sourceMembers = new JsonArray((await store.QueryAsync("""
                                                                  SELECT u."Id"::text, COALESCE(u."UserName", ''),
                                                                         COALESCE(host(u."IP"), ''), COALESCE(u."LockoutEnd"::text, ''),
                                                                         (SELECT count(*) FROM "Submissions" s
                                                                          WHERE s."UserId" = u."Id" AND s."GameId" = @g)::int
                                                                  FROM "TeamUserInfo" tu
                                                                  JOIN "AspNetUsers" u ON u."Id" = tu."MembersId"
                                                                  WHERE tu."TeamsId" = @st
                                                                  """,
                r => (JsonNode)new JsonObject
                {
                    ["user_id"] = r.GetString(0),
                    ["user_name"] = r.GetString(1),
                    ["ip"] = r.GetString(2),
                    ["lockout_end"] = r.GetString(3),
                    ["submissions"] = r.GetInt32(4),
                    ["banned"] = r.GetString(3).Length > 0 &&
                                 DateTimeOffset.TryParse(r.GetString(3), out var until) &&
                                 until > DateTimeOffset.UtcNow
                }, token, ("g", gameId), ("st", sourceTeamId))).ToArray());

        var events = await store.QueryAsync("""
                                            SELECT e.kind, e.ts::text, COALESCE(e.challenge_id, 0)
                                            FROM ac.event e
                                            JOIN "Participations" p ON p."Id" = e.participation_id
                                            WHERE e.game_id = @g AND p."TeamId" = @t
                                              AND (@c = 0 OR e.challenge_id = @c)
                                            ORDER BY e.ts DESC LIMIT 50
                                            """,
            r => new JsonObject
            {
                ["kind"] = r.GetString(0),
                ["ts"] = r.GetString(1),
                ["challenge_id"] = r.GetInt32(2)
            }, token, ("g", gameId), ("t", teamId), ("c", challengeId));

        return new JsonObject
        {
            ["alert"] = new JsonObject
            {
                ["id"] = alert.Id,
                ["rule"] = alert.Rule,
                ["title"] = alert.Title,
                ["score"] = alert.Score,
                ["detail"] = alert.Detail?.DeepClone(),
                ["status"] = alert.Status
            },
            ["members"] = new JsonArray(members.Select(m => (JsonNode)m).ToArray()),
            ["source_team"] = sourceTeam,
            ["source_team_id"] = sourceTeamId,
            ["source_members"] = sourceMembers,
            ["submissions"] = new JsonArray(submissions.Select(m => (JsonNode)m).ToArray()),
            ["events"] = new JsonArray(events.Select(m => (JsonNode)m).ToArray())
        };
    }

    /// <summary>已关闭告警重新打开（人工复核后确认仍需跟进）。</summary>
    public Task<int> ReopenAsync(long alertId, string actor, CancellationToken token = default) =>
        store.ExecAsync("""
                        UPDATE ac.alert
                        SET status = 0, ack_by = NULL, ack_at = NULL, handled_by = NULL, handled_at = NULL,
                            action = NULL, reason = NULL, resolution = NULL, updated_at = now()
                        WHERE id = @id AND status <> 0
                        """, token, ("id", alertId));

    private static string BuildResolution(AcAlertRow alert, string action, string reason, string? account = null)
    {
        var who = alert.SubjectName ?? $"队伍 #{alert.SubjectId}";
        var why = string.IsNullOrWhiteSpace(reason) ? "未填写原因" : reason.Trim();
        return action switch
        {
            AcActions.Suspend => $"{who} 已停赛并移出排行榜。依据 {alert.Rule}（{alert.Title}）。原因：{why}",
            AcActions.LockTeam => $"{who} 队伍已被锁定（无法启动新容器 / 继续提交）。依据 {alert.Rule}。原因：{why}",
            AcActions.MarkCheat => $"{who} 该次提交已标记为作弊。依据 {alert.Rule}。原因：{why}",
            AcActions.Warn => $"已向 {who} 发出警告，成绩暂不处理。依据 {alert.Rule}。原因：{why}",
            AcActions.Restore => $"{who} 的处置已撤销，状态恢复。依据 {alert.Rule}。原因：{why}",
            AcActions.LockUser => $"{account ?? who} 的账号已被封禁登录（{who} 其他成员不受影响）。依据 {alert.Rule}。原因：{why}",
            AcActions.Ignore => $"已忽略 {who} 的 {alert.Rule} 告警。原因：{why}",
            _ => $"{who} 处置动作 {action} 已执行。原因：{why}"
        };
    }
}
