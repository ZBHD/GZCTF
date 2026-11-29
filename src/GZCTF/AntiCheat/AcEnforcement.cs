using System.Text;
using System.Text.Json.Nodes;
using GZCTF.Models.Data;
using GZCTF.Repositories.Interface;
using GZCTF.Utils;
using Microsoft.EntityFrameworkCore;

namespace GZCTF.AntiCheat;

/// <summary>
/// 处置执行与查询。所有动作都先抓 before_state 写进 ac.action，支持回滚、批量与双边连坐处置。
/// </summary>
public sealed class AcEnforcement(
    AppDbContext db,
    AcStore store,
    AcQuarantineService quarantine,
    IGameNoticeRepository noticeRepository)
{
    public sealed record AlertQueryResult(int Total, int Pending, int QuarantinedCount, List<AcAlertRow> Items);

    private const string SelectColumns = """
                                         SELECT a.id, a.game_id, a.level, a.rule, a.subject_type, a.subject_id, a.subject_name,
                                                a.challenge_id, a.score, a.hit_count, a.title, a.detail::text, a.evidences::text,
                                                a.status, a.ack_by, a.ack_at::text, a.handled_by, a.handled_at::text,
                                                a.action, a.reason, a.resolution, a.raised_at::text, a.last_hit_at::text,
                                                EXISTS (
                                                    SELECT 1 FROM ac.quarantine q
                                                    WHERE q.game_id = a.game_id AND q.subject_type = 1
                                                      AND q.subject_id = a.subject_id::text AND q.status = 1
                                                ) AS quarantined
                                         FROM ac.alert a
                                         """;

    public async Task<AcAlertRow?> GetAsync(long id, CancellationToken token = default)
    {
        var rows = await store.QueryAsync(SelectColumns + " WHERE a.id = @id", Map, token, ("id", id));
        return rows.FirstOrDefault();
    }

    public async Task<AlertQueryResult> QueryPagedAsync(
        int? gameId,
        short? status,
        string? level,
        string[]? rules,
        int? challengeId,
        string? q,
        bool? quarantinedOnly,
        string? sort,
        int page,
        int pageSize,
        CancellationToken token = default)
    {
        var where = new List<string>();
        var args = new List<(string, object?)>();

        if (gameId is { } g && g > 0)
        {
            where.Add("a.game_id = @g");
            args.Add(("g", g));
        }

        if (status is { } st)
        {
            where.Add("a.status = @s");
            args.Add(("s", st));
        }

        if (!string.IsNullOrWhiteSpace(level) && level != "all")
        {
            where.Add("a.level = @lv");
            args.Add(("lv", level.Trim()));
        }

        if (rules is { Length: > 0 })
        {
            where.Add("a.rule = ANY(@rules)");
            args.Add(("rules", rules));
        }

        if (challengeId is { } cid && cid > 0)
        {
            where.Add("a.challenge_id = @cid");
            args.Add(("cid", cid));
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            where.Add("(COALESCE(a.subject_name, '') ILIKE @q OR a.title ILIKE @q OR a.detail::text ILIKE @q)");
            args.Add(("q", $"%{q.Trim()}%"));
        }

        if (quarantinedOnly == true)
        {
            where.Add("""
                      EXISTS (
                          SELECT 1 FROM ac.quarantine q
                          WHERE q.game_id = a.game_id AND q.subject_type = 1
                            AND q.subject_id = a.subject_id::text AND q.status = 1
                      )
                      """);
        }

        var whereClause = where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "";

        var orderBy = sort switch
        {
            "score" => " ORDER BY (a.status = 0) DESC, a.score DESC, a.last_hit_at DESC",
            "hits" => " ORDER BY (a.status = 0) DESC, a.hit_count DESC, a.last_hit_at DESC",
            _ => " ORDER BY (a.status = 0) DESC, a.last_hit_at DESC, a.id DESC"
        };

        var total = (int)await store.ScalarAsync<long>($"SELECT count(*) FROM ac.alert a{whereClause}", token,
            args.ToArray());

        var gameFilter = gameId is { } gid && gid > 0 ? "WHERE game_id = @g" : "";
        var gameArgs = gameId is { } gid2 && gid2 > 0
            ? new (string, object?)[] { ("g", gid2) }
            : [];

        var pending = (int)await store.ScalarAsync<long>(
            $"SELECT count(*) FROM ac.alert {(gameFilter.Length > 0 ? gameFilter + " AND status = 0" : "WHERE status = 0")}",
            token, gameArgs);

        var quarantinedCount = (int)await store.ScalarAsync<long>(
            $"SELECT count(*) FROM ac.quarantine {(gameFilter.Length > 0 ? gameFilter + " AND status = 1" : "WHERE status = 1")}",
            token, gameArgs);

        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 200);
        var offset = (safePage - 1) * safeSize;

        var pageArgs = new List<(string, object?)>(args) { ("lim", safeSize), ("off", offset) };
        var items = await store.QueryAsync(
            $"{SelectColumns}{whereClause}{orderBy} LIMIT @lim OFFSET @off",
            Map, token, pageArgs.ToArray());

        return new AlertQueryResult(total, pending, quarantinedCount, items);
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
        ChallengeId = r.GetInt32(7),
        Score = r.GetInt32(8),
        HitCount = r.GetInt32(9),
        Title = r.GetString(10),
        Detail = JsonNode.Parse(r.GetString(11)),
        Evidences = r.IsDBNull(12) ? null : JsonNode.Parse(r.GetString(12)),
        Status = r.GetInt16(13),
        AckBy = r.IsDBNull(14) ? null : r.GetString(14),
        AckAt = r.IsDBNull(15) ? null : r.GetString(15),
        HandledBy = r.IsDBNull(16) ? null : r.GetString(16),
        HandledAt = r.IsDBNull(17) ? null : r.GetString(17),
        Action = r.IsDBNull(18) ? null : r.GetString(18),
        Reason = r.IsDBNull(19) ? null : r.GetString(19),
        Resolution = r.IsDBNull(20) ? null : r.GetString(20),
        RaisedAt = r.GetString(21),
        LastHitAt = r.IsDBNull(22) ? null : r.GetString(22),
        Quarantined = r.GetBoolean(23)
    };

    /// <summary>抢单：谁先点开/认领谁拿走，避免两个管理员同时处置。</summary>
    public async Task<bool> AckAsync(long alertId, string actor, CancellationToken token = default)
    {
        var n = await store.ExecAsync("""
                                      UPDATE ac.alert SET ack_by = @a, ack_at = now(), updated_at = now()
                                      WHERE id = @id AND status = 0 AND (ack_by IS NULL OR ack_by = @a)
                                      """, token, ("id", alertId), ("a", actor));
        return n > 0;
    }

    public async Task<string> HandleAsync(long alertId, string action, string reason, string actor,
        Guid[]? userIds = null, bool includeSourceTeam = false, bool broadcastNotice = false,
        CancellationToken token = default)
    {
        if (!AcActions.All.Contains(action))
            throw new ArgumentException($"unknown action: {action}", nameof(action));

        var alert = await GetAsync(alertId, token) ?? throw new InvalidOperationException("alert not found");
        var before = new JsonObject();
        var gameId = alert.GameId;
        var teamId = alert.SubjectId;
        var sourceTeamId = alert.Detail?["source_team_id"]?.GetValue<int>() ?? 0;

        var targetTeamIds = new List<int>();
        if (teamId > 0) targetTeamIds.Add(teamId);
        if (includeSourceTeam && sourceTeamId > 0 && sourceTeamId != teamId)
            targetTeamIds.Add(sourceTeamId);

        var lockedAccounts = new List<string>();

        var parts = targetTeamIds.Count > 0
            ? await db.Participations
                .Where(p => p.GameId == gameId && targetTeamIds.Contains(p.TeamId))
                .ToListAsync(token)
            : [];

        var undo = action == AcActions.Restore;
        var target = undo ? alert.Action ?? "" : action;

        if (undo)
        {
            before["participations"] = new JsonArray(parts
                .Select(p => (JsonNode)new JsonObject { ["id"] = p.Id, ["status"] = (int)p.Status })
                .ToArray());
            await UndoAsync(alertId, teamId, token);
            foreach (var tid in targetTeamIds)
                await quarantine.ReleaseTeamAsync(gameId, tid, actor, $"撤销处置: {reason}", 2, token, alertId);
        }
        else if (target == AcActions.Quarantine)
        {
            foreach (var tid in targetTeamIds)
                await quarantine.QuarantineTeamAsync(gameId, tid, alertId, alert.Rule,
                    string.IsNullOrWhiteSpace(reason) ? alert.Title : reason, actor, token);
        }
        else if (target == AcActions.Release)
        {
            foreach (var tid in targetTeamIds)
                await quarantine.ReleaseTeamAsync(gameId, tid, actor,
                    string.IsNullOrWhiteSpace(reason) ? "管理员放行" : reason, 2, token, alertId);
        }
        else if (target == AcActions.Ignore)
        {
            foreach (var tid in targetTeamIds)
                await quarantine.ReleaseTeamAsync(gameId, tid, actor, "告警已忽略，解除隔离", 2, token, alertId);
        }
        else if (target == AcActions.Warn)
        {
            var msg = string.IsNullOrWhiteSpace(reason)
                ? $"裁判组对您的队伍发出反作弊警告（规则 {alert.Rule}），请遵守比赛规范。"
                : $"裁判组警告：{reason.Trim()}";
            foreach (var tid in targetTeamIds)
            {
                await quarantine.SendWarningAsync(gameId, tid, alert.Rule, "裁判组反作弊警告", msg, token);
                await quarantine.ReleaseTeamAsync(gameId, tid, actor, "已发出警告并解除隔离", 2, token, alertId);
            }
        }
        else if (target == AcActions.Suspend)
        {
            before["participations"] = new JsonArray(parts
                .Select(p => (JsonNode)new JsonObject { ["id"] = p.Id, ["status"] = (int)p.Status })
                .ToArray());

            foreach (var p in parts)
                p.Status = ParticipationStatus.Suspended;

            foreach (var tid in targetTeamIds)
                await quarantine.ReleaseTeamAsync(gameId, tid, actor, "已转为正式停赛", 3, token, alertId);
        }
        else if (target == AcActions.LockTeam)
        {
            var teams = await db.Teams.Where(t => targetTeamIds.Contains(t.Id)).ToListAsync(token);
            before["teams"] = new JsonArray(teams
                .Select(t => (JsonNode)new JsonObject { ["id"] = t.Id, ["locked"] = t.Locked })
                .ToArray());
            foreach (var t in teams)
                t.Locked = true;

            // Team.Locked 只控制队伍成员变更，不能阻止提交/开容器；使用隔离态真正封锁比赛操作。
            foreach (var tid in targetTeamIds)
                await quarantine.QuarantineTeamAsync(gameId, tid, alertId, "LOCK",
                    string.IsNullOrWhiteSpace(reason) ? "管理员锁定队伍" : reason, actor, token);
        }
        else if (target == AcActions.LockUser)
        {
            var resolvedIds = new HashSet<Guid>();
            if (userIds is { Length: > 0 })
            {
                foreach (var u in userIds)
                    if (u != Guid.Empty)
                        resolvedIds.Add(u);
            }
            else if (Guid.TryParse(alert.Detail?["user_id"]?.GetValue<string>(), out var detailUid))
            {
                resolvedIds.Add(detailUid);
            }

            if (resolvedIds.Count == 0)
                throw new ArgumentException("请选择至少一个涉案账号");

            // 只允许封禁当前案件涉案队伍或源队伍中的成员，禁止通过构造 userIds 越权封禁无关账号。
            var allowedTeamIds = targetTeamIds.ToHashSet();
            if (sourceTeamId > 0)
                allowedTeamIds.Add(sourceTeamId);

            List<Guid> allowedUsers = allowedTeamIds.Count == 0
                ? []
                : await db.UserParticipations
                    .Where(up => up.GameId == gameId && allowedTeamIds.Contains(up.TeamId))
                    .Select(up => up.UserId)
                    .ToListAsync(token);

            var allowedUserSet = allowedUsers.ToHashSet();
            if (resolvedIds.Any(id => !allowedUserSet.Contains(id)))
                throw new ArgumentException("只能封禁当前案件关联队伍的成员");

            {
                var users = await db.Users.Where(u => resolvedIds.Contains(u.Id)).ToListAsync(token);
                var userSnapshots = new JsonArray();
                foreach (var user in users)
                {
                    userSnapshots.Add(new JsonObject
                    {
                        ["id"] = user.Id.ToString(),
                        ["lockout_end"] = user.LockoutEnd?.ToString("O")
                    });
                    user.LockoutEnd = DateTimeOffset.UtcNow.AddYears(100);
                    user.LockoutEnabled = true;
                    lockedAccounts.Add(user.UserName ?? user.Id.ToString());
                }

                before["users"] = userSnapshots;
            }

            foreach (var tid in targetTeamIds)
                await quarantine.ReleaseTeamAsync(gameId, tid, actor, "已封禁涉事账号并解除队伍隔离", 3, token, alertId);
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

            foreach (var tid in targetTeamIds)
                await quarantine.ReleaseTeamAsync(gameId, tid, actor, "已标记作弊", 3, token, alertId);
        }

        await db.SaveChangesAsync(token);

        var accountText = lockedAccounts.Count > 0 ? string.Join("、", lockedAccounts) : null;
        var resolution = BuildResolution(alert, action, reason, accountText, includeSourceTeam && sourceTeamId > 0);
        var after = new JsonObject
        {
            ["action"] = action,
            ["reason"] = reason,
            ["include_source_team"] = includeSourceTeam,
            ["broadcast_notice"] = broadcastNotice
        };

        if (broadcastNotice && action is not (AcActions.Ignore or AcActions.Release))
        {
            await noticeRepository.AddNotice(new GameNotice
            {
                GameId = gameId,
                Type = NoticeType.Normal,
                Values = [$"【反作弊通报】{resolution}"]
            }, token);
        }

        await store.ExecAsync("""
                              INSERT INTO ac.action (alert_id, actor, action, before_state, after_state)
                              VALUES (@id, @a, @act, @b::jsonb, @af::jsonb)
                              """, token,
            ("id", alertId), ("a", actor), ("act", action),
            ("b", before.ToJsonString()), ("af", after.ToJsonString()));

        // quarantine / release 只改变隔离状态，不直接关闭告警（仍需最终定性处理）
        var keepOpen = action is AcActions.Restore or AcActions.Quarantine or AcActions.Release;
        await store.ExecAsync("""
                              UPDATE ac.alert
                              SET status = @st, handled_by = @a, handled_at = now(), action = @act,
                                  reason = @r, resolution = @res, updated_at = now()
                              WHERE id = @id
                              """, token,
            ("st", keepOpen ? (short)0 : (short)2),
            ("id", alertId), ("a", actor), ("act", action), ("r", reason), ("res", resolution));

        return resolution;
    }

    public async Task<JsonObject> BatchHandleAsync(long[] alertIds, string action, string reason, string actor,
        bool includeSourceTeam = false, bool broadcastNotice = false, CancellationToken token = default)
    {
        var succeeded = new JsonArray();
        var failed = new JsonArray();

        foreach (var id in alertIds.Distinct())
        {
            try
            {
                var res = await HandleAsync(id, action, reason, actor, null, includeSourceTeam, broadcastNotice, token);
                succeeded.Add(new JsonObject { ["id"] = id, ["resolution"] = res });
            }
            catch (Exception e)
            {
                failed.Add(new JsonObject { ["id"] = id, ["error"] = e.Message });
            }
        }

        return new JsonObject
        {
            ["total"] = alertIds.Length,
            ["succeeded"] = succeeded.Count,
            ["failed"] = failed.Count,
            ["items"] = succeeded,
            ["errors"] = failed
        };
    }

    /// <summary>按 ac.action.before_state 回滚一次处置。</summary>
    private async Task UndoAsync(long alertId, int teamId, CancellationToken token)
    {
        var raw = await store.ScalarAsync<string>("""
                                                  SELECT before_state::text FROM ac.action
                                                  WHERE alert_id = @id AND action NOT IN ('restore', 'quarantine', 'release')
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

        if (state["teams"] is JsonArray teamsArr)
        {
            foreach (var item in teamsArr)
            {
                if (item?["id"] is not JsonNode tidNode || item["locked"] is not JsonNode lkNode)
                    continue;
                var tid = tidNode.GetValue<int>();
                var team = await db.Teams.FirstOrDefaultAsync(t => t.Id == tid, token);
                if (team is not null)
                    team.Locked = lkNode.GetValue<bool>();
            }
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

    /// <summary>告警展开：涉案队伍成员、该题提交记录（含提交当刻真实 IP）、交互埋点与历史证据列表。</summary>
    public async Task<JsonNode> LogsAsync(long alertId, CancellationToken token = default)
    {
        var alert = await GetAsync(alertId, token) ?? throw new InvalidOperationException("alert not found");
        var gameId = alert.GameId;
        var teamId = alert.SubjectId;
        var challengeId = alert.ChallengeId > 0
            ? alert.ChallengeId
            : alert.Detail?["challenge_id"]?.GetValue<int>() ?? 0;
        var sourceTeamId = alert.Detail?["source_team_id"]?.GetValue<int>() ?? 0;
        var sourceTeam = alert.Detail?["source_team"]?.GetValue<string>() ?? "";

        var members = teamId > 0
            ? await store.QueryAsync("""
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
                }, token, ("g", gameId), ("t", teamId))
            : [];

        var submissions = teamId > 0
            ? await store.QueryAsync("""
                                     SELECT s."Id", s."SubmitTimeUtc"::text, COALESCE(u."UserName", ''),
                                            COALESCE(NULLIF(acsub.client_ip, ''), host(u."IP"), ''), s."Answer", s."Status"::text,
                                            COALESCE(gc."Title", ''), s."TeamId", COALESCE(t."Name", '')
                                     FROM "Submissions" s
                                     LEFT JOIN "AspNetUsers" u ON u."Id" = s."UserId"
                                     LEFT JOIN "GameChallenges" gc ON gc."Id" = s."ChallengeId"
                                     LEFT JOIN "Teams" t ON t."Id" = s."TeamId"
                                     LEFT JOIN ac.sub acsub ON acsub.submission_id = s."Id"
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
                }, token, ("g", gameId), ("t", teamId), ("c", challengeId), ("st", sourceTeamId))
            : [];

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

        var events = teamId > 0
            ? await store.QueryAsync("""
                                     SELECT e.kind, e.ts::text, COALESCE(e.challenge_id, 0), COALESCE(e.client_ip, '')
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
                    ["challenge_id"] = r.GetInt32(2),
                    ["ip"] = r.GetString(3)
                }, token, ("g", gameId), ("t", teamId), ("c", challengeId))
            : [];

        return new JsonObject
        {
            ["alert"] = new JsonObject
            {
                ["id"] = alert.Id,
                ["rule"] = alert.Rule,
                ["title"] = alert.Title,
                ["score"] = alert.Score,
                ["hit_count"] = alert.HitCount,
                ["quarantined"] = alert.Quarantined,
                ["detail"] = alert.Detail?.DeepClone(),
                ["evidences"] = alert.Evidences?.DeepClone(),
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

    public async Task<string> ExportMarkdownAsync(long alertId, CancellationToken token = default)
    {
        var logs = (JsonObject)await LogsAsync(alertId, token);
        var alert = (JsonObject)logs["alert"]!;
        var sb = new StringBuilder();
        sb.AppendLine($"# 反作弊案件证据报告 #AC-{alertId}");
        sb.AppendLine();
        sb.AppendLine($"- **规则**：{alert["rule"]}");
        sb.AppendLine($"- **摘要**：{alert["title"]}");
        sb.AppendLine($"- **风险分**：{alert["score"]}（命中 {alert["hit_count"]} 次）");
        sb.AppendLine($"- **当前隔离态**：{(alert["quarantined"]?.GetValue<bool>() == true ? "隔离中" : "未隔离")}");
        sb.AppendLine();
        sb.AppendLine("## 涉案成员");
        sb.AppendLine("| 角色 | 用户名 | IP | 本场提交数 | 状态 |");
        sb.AppendLine("| :--- | :--- | :--- | :--- | :--- |");
        foreach (var m in (JsonArray)logs["members"]!)
            sb.AppendLine($"| 作案方 | {m!["user_name"]} | {m["ip"]} | {m["submissions"]} | {(m["banned"]?.GetValue<bool>() == true ? "已封禁" : "正常")} |");
        foreach (var m in (JsonArray)logs["source_members"]!)
            sb.AppendLine($"| 源队伍({logs["source_team"]}) | {m!["user_name"]} | {m["ip"]} | {m["submissions"]} | {(m["banned"]?.GetValue<bool>() == true ? "已封禁" : "正常")} |");
        sb.AppendLine();
        sb.AppendLine("## 提交记录");
        sb.AppendLine("| 时间 | 队伍 | 账号 | 提交 IP | 题目 | 内容 | 判定 |");
        sb.AppendLine("| :--- | :--- | :--- | :--- | :--- | :--- | :--- |");
        foreach (var s in (JsonArray)logs["submissions"]!)
            sb.AppendLine($"| {s!["ts"]} | {s["team"]} | {s["user"]} | {s["ip"]} | {s["challenge"]} | `{s["answer"]}` | {s["status"]} |");
        return sb.ToString();
    }

    /// <summary>已关闭告警重新打开（人工复核后确认仍需跟进）。</summary>
    public Task<int> ReopenAsync(long alertId, string actor, CancellationToken token = default) =>
        store.ExecAsync("""
                        UPDATE ac.alert
                        SET status = 0, ack_by = NULL, ack_at = NULL, handled_by = NULL, handled_at = NULL,
                            action = NULL, reason = NULL, resolution = NULL, updated_at = now()
                        WHERE id = @id AND status <> 0
                        """, token, ("id", alertId));

    private static string BuildResolution(AcAlertRow alert, string action, string reason, string? account = null,
        bool dualTeam = false)
    {
        var who = alert.SubjectName ?? $"队伍 #{alert.SubjectId}";
        if (dualTeam)
            who += " 及源队伍";
        var why = string.IsNullOrWhiteSpace(reason) ? "未填写原因" : reason.Trim();
        return action switch
        {
            AcActions.Quarantine => $"{who} 已进入风控隔离状态，前端切换为核查等待页。依据 {alert.Rule}。原因：{why}",
            AcActions.Release => $"{who} 已解除风控隔离，恢复正常比赛。依据 {alert.Rule}。原因：{why}",
            AcActions.Suspend => $"{who} 已停赛并移出排行榜。依据 {alert.Rule}。原因：{why}",
            AcActions.LockTeam => $"{who} 队伍已被锁定。依据 {alert.Rule}。原因：{why}",
            AcActions.MarkCheat => $"{who} 该次提交已标记为作弊。依据 {alert.Rule}。原因：{why}",
            AcActions.Warn => $"已向 {who} 发送站内警告弹窗，成绩暂不处理。依据 {alert.Rule}。原因：{why}",
            AcActions.Restore => $"{who} 的处置已撤销，状态恢复。依据 {alert.Rule}。原因：{why}",
            AcActions.LockUser => $"{account ?? who} 的账号已被封禁登录。依据 {alert.Rule}。原因：{why}",
            AcActions.Ignore => $"已忽略 {who} 的 {alert.Rule} 告警并解除隔离。原因：{why}",
            _ => $"{who} 处置动作 {action} 已执行。原因：{why}"
        };
    }
}
