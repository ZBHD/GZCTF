using System.Text.Json.Nodes;
using GZCTF.Hubs;
using GZCTF.Hubs.Clients;
using GZCTF.Models.Data;
using Microsoft.AspNetCore.SignalR;

namespace GZCTF.AntiCheat;

/// <summary>
/// 检测核心。在判题之后或事件到达时调用，异常全吞，绝不影响正常判题流程。
/// 归属判定的权威来源是上游 GameInstances ⋈ FlagContexts（明文比对），
/// ac.flag 只是本地留痕，不承担判定。
/// </summary>
public sealed class AcDetector(
    AcStore store,
    AcSettings settings,
    AcQuarantineService quarantine,
    IHubContext<MonitorHub, IMonitorClient> monitorHub,
    ILogger<AcDetector> logger)
{
    /// <summary>记录交互事件（challenge_view / attachment_download / container_start），D01c 依赖它。</summary>
    public Task RecordInteractionAsync(int gameId, int participationId, int challengeId, string kind,
        Guid? userId = null, string? clientIp = null, string? userAgent = null,
        JsonNode? payload = null, CancellationToken token = default) =>
        store.ExecAsync("""
                        INSERT INTO ac.event (game_id, participation_id, challenge_id, kind, user_id, client_ip, user_agent, payload)
                        VALUES (@g, @p, @c, @k, CAST(@u AS uuid), CAST(@ip AS text), CAST(@ua AS text), @d::jsonb)
                        """, token,
            ("g", gameId), ("p", participationId), ("c", challengeId), ("k", kind),
            ("u", userId), ("ip", clientIp), ("ua", userAgent),
            ("d", payload?.ToJsonString() ?? "{}"));

    /// <summary>在附件下载时根据文件 hash 自动关联用户正在参加的比赛与题目并记录 attachment_download。</summary>
    public async Task RecordAttachmentDownloadByHashAsync(Guid userId, string hash, string? clientIp,
        string? userAgent, CancellationToken token = default)
    {
        try
        {
            var matches = await store.QueryAsync("""
                                                 SELECT DISTINCT p."GameId", p."Id", gc."Id"
                                                 FROM "Attachments" a
                                                 JOIN "LocalFiles" lf ON lf."Id" = a."LocalFileId"
                                                 JOIN "GameChallenges" gc ON gc."AttachmentId" = a."Id"
                                                 JOIN "Participations" p ON p."GameId" = gc."GameId"
                                                 JOIN "TeamUserInfo" tu ON tu."TeamsId" = p."TeamId"
                                                 WHERE lf."Hash" = @h AND tu."MembersId" = CAST(@u AS uuid)
                                                 LIMIT 5
                                                 """,
                r => (GameId: r.GetInt32(0), PartId: r.GetInt32(1), ChallengeId: r.GetInt32(2)),
                token, ("h", hash), ("u", userId));

            foreach (var (g, p, c) in matches)
                await RecordInteractionAsync(g, p, c, "attachment_download", userId, clientIp, userAgent, token: token);
        }
        catch (Exception e)
        {
            logger.LogDebug(e, "[AntiCheat] record attachment download failed for hash {Hash}", hash);
        }
    }

    /// <summary>
    /// 提交前置限速检查（真正执行 limits.total_per_challenge 与 limits.window_count / window_minutes）。
    /// 超限时向选手推送小弹窗提醒并拒绝提交。
    /// </summary>
    public async Task<AcLimitCheckResult> CheckSubmitLimitAsync(int gameId, int participationId, int challengeId,
        int teamId, Guid userId, CancellationToken token = default)
    {
        try
        {
            if (await quarantine.IsSubjectWhitelistedAsync(gameId, teamId, userId, token))
                return new AcLimitCheckResult(true, null);

            var cfg = await settings.GetAsync(token);
            var totalLimit = cfg.Int("limits.total_per_challenge", 30);
            var windowCount = cfg.Int("limits.window_count", 12);
            var windowMinutes = cfg.Int("limits.window_minutes", 10);

            if (totalLimit > 0)
            {
                var total = await store.ScalarAsync<long>("""
                                                          SELECT count(*) FROM ac.sub
                                                          WHERE game_id = @g AND participation_id = @p AND challenge_id = @c
                                                          """, token,
                    ("g", gameId), ("p", participationId), ("c", challengeId));

                if (total >= totalLimit)
                {
                    var msg = $"该题提交次数已达上限（{totalLimit} 次），请停止盲目尝试。";
                    await quarantine.SendWarningAsync(gameId, teamId, AcRules.D04, "提交频率受限提醒", msg, token);
                    return new AcLimitCheckResult(false, msg);
                }
            }

            if (windowCount > 0 && windowMinutes > 0)
            {
                var recent = await store.ScalarAsync<long>("""
                                                           SELECT count(*) FROM ac.sub
                                                           WHERE game_id = @g AND participation_id = @p AND challenge_id = @c
                                                             AND ts >= now() - make_interval(mins => @m)
                                                           """, token,
                    ("g", gameId), ("p", participationId), ("c", challengeId), ("m", windowMinutes));

                if (recent >= windowCount)
                {
                    var msg = $"您在 {windowMinutes} 分钟内提交过于频繁（已达 {windowCount} 次上限），请稍后再试。";
                    await quarantine.SendWarningAsync(gameId, teamId, AcRules.D04, "高频提交警告", msg, token);
                    return new AcLimitCheckResult(false, msg);
                }
            }
        }
        catch (Exception e)
        {
            logger.LogError(e, "[AntiCheat] submit limit check failed");
        }

        return new AcLimitCheckResult(true, null);
    }

    /// <summary>提交当刻即落库真实请求 IP 与 UA，防止事后登录 IP 漂移污染证据。</summary>
    public async Task RecordSubmissionMetaAsync(Submission sub, string? clientIp, string? userAgent,
        CancellationToken token = default)
    {
        try
        {
            var hash = AcHash.Normalize(sub.Answer);
            if (hash.Length == 0)
                return;

            await store.ExecAsync("""
                                  INSERT INTO ac.sub (submission_id, game_id, challenge_id, participation_id, team_id, user_id, ts, answer_hash, result, client_ip, user_agent)
                                  VALUES (@sid, @g, @c, @p, @t, CAST(@u AS uuid), CAST(@ts AS timestamptz), @h, 0, CAST(@ip AS text), CAST(@ua AS text))
                                  ON CONFLICT (submission_id) DO UPDATE
                                      SET client_ip = COALESCE(EXCLUDED.client_ip, ac.sub.client_ip),
                                          user_agent = COALESCE(EXCLUDED.user_agent, ac.sub.user_agent)
                                  """, token,
                ("sid", sub.Id), ("g", sub.GameId), ("c", sub.ChallengeId), ("p", sub.ParticipationId),
                ("t", sub.TeamId), ("u", sub.UserId), ("ts", sub.SubmitTimeUtc.UtcDateTime),
                ("h", hash), ("ip", clientIp), ("ua", userAgent));
        }
        catch (Exception e)
        {
            logger.LogDebug(e, "[AntiCheat] record submission meta failed for {Id}", sub.Id);
        }
    }

    /// <summary>
    /// 判题结果出来之后调用。<paramref name="result"/> 用上游 AnswerResult 数值：
    /// 1 = Accepted，2 = WrongAnswer。
    /// </summary>
    public async Task<IReadOnlyList<AcAlertRow>> InspectAsync(Submission sub, int result,
        CancellationToken token = default)
    {
        var raised = new List<AcAlertRow>();
        try
        {
            var hash = AcHash.Normalize(sub.Answer);
            if (hash.Length == 0)
                return raised;

            var cfg = await settings.GetAsync(token);
            var ctx = await ContextAsync(sub, token);

            await store.ExecAsync("""
                                  INSERT INTO ac.sub (submission_id, game_id, challenge_id, participation_id, team_id, user_id, ts, answer_hash, result, client_ip)
                                  VALUES (@sid, @g, @c, @p, @t, CAST(@u AS uuid), CAST(@ts AS timestamptz), @h, CAST(@r AS smallint), CAST(@ip AS text))
                                  ON CONFLICT (submission_id) DO UPDATE SET result = EXCLUDED.result
                                  """, token,
                ("sid", sub.Id), ("g", sub.GameId), ("c", sub.ChallengeId), ("p", sub.ParticipationId),
                ("t", sub.TeamId), ("u", sub.UserId), ("ts", sub.SubmitTimeUtc.UtcDateTime),
                ("h", hash), ("r", (short)result), ("ip", ctx.Ip));

            // 白名单队伍/用户只记录 ac.sub 留痕，不触发告警与隔离
            if (await quarantine.IsSubjectWhitelistedAsync(sub.GameId, sub.TeamId, sub.UserId, token))
                return raised;

            // D04：单题高频错答 + 全队窗口高频错答（告警 + 限速 + 小弹窗提醒，不隔离）
            if (result == 2 && cfg.Bool("rules.d04.enabled"))
            {
                var window = cfg.Int("rules.d04.window_minutes", 10);
                var teamThreshold = cfg.Int("rules.d04.wrong_threshold", 20);
                var chalThreshold = cfg.Int("rules.d04.per_challenge_wrong_threshold", 10);

                var wrongChal = await store.ScalarAsync<long>("""
                                                              SELECT count(*) FROM ac.sub
                                                              WHERE game_id = @g AND participation_id = @p AND challenge_id = @c AND result = 2
                                                                AND ts >= now() - make_interval(mins => @m)
                                                              """, token,
                    ("g", sub.GameId), ("p", sub.ParticipationId), ("c", sub.ChallengeId), ("m", window));

                var wrongTeam = await store.ScalarAsync<long>("""
                                                              SELECT count(*) FROM ac.sub
                                                              WHERE game_id = @g AND participation_id = @p AND result = 2
                                                                AND ts >= now() - make_interval(mins => @m)
                                                              """, token,
                    ("g", sub.GameId), ("p", sub.ParticipationId), ("m", window));

                if (wrongChal >= chalThreshold || wrongTeam >= teamThreshold)
                {
                    var isSingleChal = wrongChal >= chalThreshold;
                    var title = isSingleChal
                        ? $"队伍 {ctx.Team} 在 {window} 分钟内对题目 {ctx.Challenge} 连续错答 {wrongChal} 次"
                        : $"队伍 {ctx.Team} 在 {window} 分钟内全队累计错答 {wrongTeam} 次（当前题目 {ctx.Challenge}）";

                    var alert = await RaiseAsync(sub.GameId, AcRules.D04, "yellow",
                        cfg.Int("rules.d04.score", 45), sub.TeamId, sub.ChallengeId, title,
                        new JsonObject
                        {
                            ["wrong_count"] = isSingleChal ? wrongChal : wrongTeam,
                            ["wrong_challenge_count"] = wrongChal,
                            ["wrong_team_count"] = wrongTeam,
                            ["window_minutes"] = window,
                            ["threshold"] = isSingleChal ? chalThreshold : teamThreshold,
                            ["challenge_id"] = sub.ChallengeId,
                            ["submission_id"] = sub.Id,
                            ["team"] = ctx.Team,
                            ["user"] = ctx.User,
                            ["user_id"] = sub.UserId.ToString(),
                            ["ip"] = ctx.Ip,
                            ["ua"] = ctx.Ua,
                            ["challenge"] = ctx.Challenge,
                            ["answer"] = sub.Answer
                        }, token);
                    raised.Add(alert);

                    await quarantine.SendWarningAsync(sub.GameId, sub.TeamId, AcRules.D04,
                        "高频错答警告",
                        $"系统检测到您的队伍在 {window} 分钟内错误提交过多（{(isSingleChal ? $"本题 {wrongChal} 次" : $"全队 {wrongTeam} 次")}），请注意核对 Flag 格式，继续高频错答将触发提交限速。",
                        token);
                }
            }

            var ctype = await store.ScalarAsync<int>(
                """SELECT "Type" FROM "GameChallenges" WHERE "Id" = @c""", token, ("c", sub.ChallengeId));

            // 本题该 flag 的真实归属（上游权威）
            var owners = await store.QueryAsync("""
                                                SELECT gi."ParticipationId", p."TeamId"
                                                FROM "GameInstances" gi
                                                JOIN "FlagContexts" fc ON fc."Id" = gi."FlagId"
                                                JOIN "Participations" p ON p."Id" = gi."ParticipationId"
                                                WHERE p."GameId" = @g AND gi."ChallengeId" = @c AND fc."Flag" = @raw
                                                LIMIT 1
                                                """, r => new { P = r.GetInt32(0), T = r.GetInt32(1) }, token,
                ("g", sub.GameId), ("c", sub.ChallengeId), ("raw", sub.Answer));

            // 同一 flag 是否还挂在别的题上
            var cross = await store.QueryAsync("""
                                               SELECT gi."ChallengeId", gi."ParticipationId", p."TeamId"
                                               FROM "GameInstances" gi
                                               JOIN "FlagContexts" fc ON fc."Id" = gi."FlagId"
                                               JOIN "Participations" p ON p."Id" = gi."ParticipationId"
                                               WHERE p."GameId" = @g AND fc."Flag" = @raw AND gi."ChallengeId" <> @c
                                               LIMIT 1
                                               """, r => new { C = r.GetInt32(0), P = r.GetInt32(1), T = r.GetInt32(2) }, token,
                ("g", sub.GameId), ("c", sub.ChallengeId), ("raw", sub.Answer));

            // 静态题不会写入 GameInstance.FlagId，需要直接从 FlagContexts 检查跨题复用。
            // 只补齐“同一 flag 被当前题判为正确”的场景，避免把同队手滑误填又判错的提交升级为 D01b。
            int? staticCrossChallengeId = null;
            if (result == 1 && cross.Count == 0)
            {
                var staticCross = await store.QueryAsync("""
                                                         SELECT fc."ChallengeId"
                                                         FROM "FlagContexts" fc
                                                         JOIN "GameChallenges" gc ON gc."Id" = fc."ChallengeId"
                                                         WHERE gc."GameId" = @g AND fc."ChallengeId" <> @c AND fc."Flag" = @raw
                                                         LIMIT 1
                                                         """, r => r.GetInt32(0), token,
                    ("g", sub.GameId), ("c", sub.ChallengeId), ("raw", sub.Answer));
                if (staticCross.Count > 0)
                    staticCrossChallengeId = staticCross[0];
            }

            var ownerRow = owners.Count > 0 ? owners[0] : null;
            var owner = ownerRow?.P;

            await store.ExecAsync("""
                                  INSERT INTO ac.flag (game_id, challenge_id, participation_id, flag_hash)
                                  VALUES (@g, @c, CAST(@p AS int), @h)
                                  ON CONFLICT (game_id, challenge_id, flag_hash) DO NOTHING
                                  """, token,
                ("g", sub.GameId), ("c", sub.ChallengeId), ("p", owner), ("h", hash));

            // D01：提交他队动态 flag
            if (owner is { } src && src != sub.ParticipationId && cfg.Bool("rules.d01.enabled"))
            {
                var srcTeam = await TeamOfParticipationAsync(src, token);
                raised.Add(await RaiseAsync(sub.GameId, AcRules.D01, "red",
                    cfg.Int("rules.d01.score", 93), sub.TeamId, sub.ChallengeId,
                    $"队伍 {ctx.Team} 提交了队伍 {srcTeam} 的动态 flag（题目 {ctx.Challenge}）",
                    new JsonObject
                    {
                        ["challenge_id"] = sub.ChallengeId,
                        ["flag_hash"] = hash,
                        ["source_participation"] = src,
                        ["source_team"] = srcTeam,
                        ["source_team_id"] = ownerRow?.T ?? 0,
                        ["submission_id"] = sub.Id,
                        ["team"] = ctx.Team,
                        ["user"] = ctx.User,
                        ["user_id"] = sub.UserId.ToString(),
                        ["ip"] = ctx.Ip,
                        ["ua"] = ctx.Ua,
                        ["challenge"] = ctx.Challenge,
                        ["answer"] = sub.Answer
                    }, token));
            }

            // D01b（修复误报）：仅当通过了本题（result==1）或该 flag 属于其他队伍时才报高危；
            // 自己队伍手滑把 A 题 flag 填进 B 题判错不再报 red
            if (cross.Count > 0 && cfg.Bool("rules.d01b.enabled"))
            {
                var crossRow = cross[0];
                var isOtherTeam = crossRow.P != sub.ParticipationId;
                if (result == 1 || isOtherTeam)
                {
                    var otherTitle = await ChallengeTitleAsync(crossRow.C, token);
                    var srcTeam = isOtherTeam ? await TeamOfParticipationAsync(crossRow.P, token) : null;
                    var ruleTitle = isOtherTeam
                        ? $"队伍 {ctx.Team} 将队伍 {srcTeam} 在题目 {otherTitle} 的 flag 提交到了题目 {ctx.Challenge}"
                        : $"队伍 {ctx.Team} 用题目 {otherTitle} 的 flag 通过了题目 {ctx.Challenge}";

                    raised.Add(await RaiseAsync(sub.GameId, AcRules.D01B, "red",
                        isOtherTeam ? cfg.Int("rules.d01.score", 93) : cfg.Int("rules.d01b.score", 85),
                        sub.TeamId, sub.ChallengeId, ruleTitle,
                        new JsonObject
                        {
                            ["challenge_id"] = sub.ChallengeId,
                            ["other_challenge_id"] = crossRow.C,
                            ["source_team_id"] = crossRow.T,
                            ["source_team"] = srcTeam ?? "",
                            ["flag_hash"] = hash,
                            ["submission_id"] = sub.Id,
                            ["team"] = ctx.Team,
                            ["user"] = ctx.User,
                            ["user_id"] = sub.UserId.ToString(),
                            ["ip"] = ctx.Ip,
                            ["ua"] = ctx.Ua,
                            ["challenge"] = ctx.Challenge,
                            ["answer"] = sub.Answer
                        }, token));
                }
            }

            // 静态题跨题复用：例如两道题误用了同一个 flag，且当前题因此判对。
            if (staticCrossChallengeId is { } staticOtherId && cfg.Bool("rules.d01b.enabled"))
            {
                var otherTitle = await ChallengeTitleAsync(staticOtherId, token);
                raised.Add(await RaiseAsync(sub.GameId, AcRules.D01B, "red",
                    cfg.Int("rules.d01b.score", 85), sub.TeamId, sub.ChallengeId,
                    $"队伍 {ctx.Team} 用题目 {otherTitle} 的静态 flag 通过了题目 {ctx.Challenge}",
                    new JsonObject
                    {
                        ["challenge_id"] = sub.ChallengeId,
                        ["other_challenge_id"] = staticOtherId,
                        ["source_team_id"] = 0,
                        ["source_team"] = "",
                        ["flag_hash"] = hash,
                        ["submission_id"] = sub.Id,
                        ["team"] = ctx.Team,
                        ["user"] = ctx.User,
                        ["user_id"] = sub.UserId.ToString(),
                        ["ip"] = ctx.Ip,
                        ["ua"] = ctx.Ua,
                        ["challenge"] = ctx.Challenge,
                        ["answer"] = sub.Answer,
                        ["static_cross"] = true
                    }, token));
            }

            // D01c（修复绕过 + 增加极速秒杀检测）：不再要求 subs == 1
            if (result == 1 && ctype <= 1 && owner is null && cross.Count == 0 &&
                staticCrossChallengeId is null && cfg.Bool("rules.d01c.enabled"))
            {
                var firstTs = await store.ScalarAsync<DateTime?>("""
                                                                 SELECT min(ts) FROM ac.event
                                                                 WHERE game_id = @g AND participation_id = @p AND challenge_id = @c
                                                                 """, token,
                    ("g", sub.GameId), ("p", sub.ParticipationId), ("c", sub.ChallengeId));

                if (firstTs is null)
                {
                    raised.Add(await RaiseAsync(sub.GameId, AcRules.D01C, "red",
                        cfg.Int("rules.d01c.score", 87), sub.TeamId, sub.ChallengeId,
                        $"队伍 {ctx.Team} 未查看题目、未下载附件即通过静态题 {ctx.Challenge}",
                        new JsonObject
                        {
                            ["challenge_id"] = sub.ChallengeId,
                            ["prior_interactions"] = 0,
                            ["submission_id"] = sub.Id,
                            ["team"] = ctx.Team,
                            ["user"] = ctx.User,
                            ["user_id"] = sub.UserId.ToString(),
                            ["ip"] = ctx.Ip,
                            ["ua"] = ctx.Ua,
                            ["challenge"] = ctx.Challenge,
                            ["answer"] = sub.Answer
                        }, token));
                }
                else
                {
                    var minSeconds = cfg.Int("rules.d01c.min_solve_seconds", 5);
                    var minScore = cfg.Int("rules.d01c.min_score_for_fast", 100);
                    var elapsed = (sub.SubmitTimeUtc.UtcDateTime - DateTime.SpecifyKind(firstTs.Value, DateTimeKind.Utc)).TotalSeconds;
                    if (minSeconds > 0 && elapsed >= 0 && elapsed < minSeconds)
                    {
                        var origScore = minScore > 0
                            ? await store.ScalarAsync<int>(
                                """SELECT COALESCE("OriginalScore", 0) FROM "GameChallenges" WHERE "Id" = @c""",
                                token, ("c", sub.ChallengeId))
                            : int.MaxValue;

                        if (minScore <= 0 || origScore >= minScore)
                            raised.Add(await RaiseAsync(sub.GameId, AcRules.D01CFast, "yellow", 60,
                                sub.TeamId, sub.ChallengeId,
                                $"队伍 {ctx.Team} 在查看题目后仅 {elapsed:F1} 秒即通过静态题 {ctx.Challenge}",
                                new JsonObject
                                {
                                    ["challenge_id"] = sub.ChallengeId,
                                    ["elapsed_seconds"] = Math.Round(elapsed, 2),
                                    ["min_solve_seconds"] = minSeconds,
                                    ["original_score"] = origScore,
                                    ["submission_id"] = sub.Id,
                                    ["team"] = ctx.Team,
                                    ["user"] = ctx.User,
                                    ["user_id"] = sub.UserId.ToString(),
                                    ["ip"] = ctx.Ip,
                                    ["ua"] = ctx.Ua,
                                    ["challenge"] = ctx.Challenge,
                                    ["answer"] = sub.Answer
                                }, token));
                    }
                }
            }
        }
        catch (Exception e)
        {
            logger.LogError(e, "[AntiCheat] inspect failed for submission {Id}", sub.Id);
        }

        return raised;
    }

    /// <summary>
    /// D05：处理蜜罐端口服务上报的端口扫描事件。
    /// 线上/线下自适应：
    /// - 同 IP 命中白名单或关联多支队伍（校园网/线下赛共享 NAT）：仅高优告警，不自动隔离，防误杀；
    /// - 同 IP 仅关联 1 支队伍且非白名单：按自动隔离策略执行队伍隔离。
    /// </summary>
    public async Task<JsonObject> HandlePortScanAsync(string srcIp, int[] ports, int hitCount, string? sample,
        int? gameIdHint = null, CancellationToken token = default)
    {
        var cfg = await settings.GetAsync(token);
        if (!cfg.Bool("rules.d05.enabled", true))
            return new JsonObject { ["ignored"] = true, ["reason"] = "d05_disabled" };

        var normalizedIp = srcIp.Trim();
        var activeGameIds = gameIdHint is { } gh && gh > 0
            ? new List<int> { gh }
            : await store.QueryAsync("""
                                     SELECT "Id" FROM "Games"
                                     WHERE "StartTimeUtc" <= now() AND ("EndTimeUtc" >= now() OR "PracticeMode" = true)
                                     """, r => r.GetInt32(0), token);

        var raisedCount = 0;
        var quarantinedCount = 0;

        foreach (var gId in activeGameIds)
        {
            var ipWhitelisted = await quarantine.IsIpWhitelistedAsync(gId, normalizedIp, token);

            // 通过近期提交、交互埋点和用户表 IP 反查该 IP 关联的队伍
            var teams = await store.QueryAsync("""
                                               SELECT DISTINCT t."Id", COALESCE(t."Name", '')
                                               FROM "Participations" p
                                               JOIN "Teams" t ON t."Id" = p."TeamId"
                                               JOIN "TeamUserInfo" tu ON tu."TeamsId" = t."Id"
                                               JOIN "AspNetUsers" u ON u."Id" = tu."MembersId"
                                               WHERE p."GameId" = @g
                                                 AND (
                                                     host(u."IP") = @ip
                                                     OR EXISTS (SELECT 1 FROM ac.sub s WHERE s.game_id = @g AND s.team_id = t."Id" AND s.client_ip = @ip)
                                                     OR EXISTS (SELECT 1 FROM ac.event e WHERE e.game_id = @g AND e.participation_id = p."Id" AND e.client_ip = @ip)
                                                 )
                                               """, r => (TeamId: r.GetInt32(0), TeamName: r.GetString(1)),
                token, ("g", gId), ("ip", normalizedIp));

            var sharedNat = ipWhitelisted || teams.Count > 1;
            var portStr = string.Join(", ", ports.Take(10));

            if (teams.Count == 0)
            {
                // 匿名扫描，记录到 subject_id = 0 便于运维追踪
                await RaiseAsync(gId, AcRules.D05, "yellow", 60, 0, 0,
                    $"未知来源 IP {normalizedIp} 探测蜜罐端口（{portStr}，共 {hitCount} 次）",
                    new JsonObject
                    {
                        ["ip"] = normalizedIp,
                        ["ports"] = new JsonArray(ports.Select(p => (JsonNode)p).ToArray()),
                        ["hit_count"] = hitCount,
                        ["sample"] = sample ?? "",
                        ["shared_nat"] = false,
                        ["matched_teams"] = 0
                    }, token, allowAutoQuarantine: false);
                raisedCount++;
                continue;
            }

            var teamNames = teams.Select(t => t.TeamName).ToArray();
            foreach (var (tid, tname) in teams)
            {
                if (await quarantine.IsSubjectWhitelistedAsync(gId, tid, null, token))
                    continue;

                var title = sharedNat
                    ? $"[共享IP疑似扫端口] {normalizedIp} 命中蜜罐端口（{portStr}），同 IP 关联 {teams.Count} 支队伍（含 {tname}），请人工核实"
                    : $"队伍 {tname}（IP {normalizedIp}）探测蜜罐端口（{portStr}，共 {hitCount} 次），疑似 AI/工具扫端口";

                var alert = await RaiseAsync(gId, AcRules.D05, "red",
                    cfg.Int("rules.d05.score", 95), tid, 0, title,
                    new JsonObject
                    {
                        ["ip"] = normalizedIp,
                        ["team"] = tname,
                        ["ports"] = new JsonArray(ports.Select(p => (JsonNode)p).ToArray()),
                        ["hit_count"] = hitCount,
                        ["sample"] = sample ?? "",
                        ["shared_nat"] = sharedNat,
                        ["ip_whitelisted"] = ipWhitelisted,
                        ["matched_teams"] = new JsonArray(teamNames.Select(n => (JsonNode)n).ToArray())
                    }, token, allowAutoQuarantine: !sharedNat);

                raisedCount++;
                if (alert.Quarantined)
                    quarantinedCount++;
            }
        }

        return new JsonObject
        {
            ["ip"] = normalizedIp,
            ["games"] = activeGameIds.Count,
            ["raised"] = raisedCount,
            ["quarantined"] = quarantinedCount
        };
    }

    private async Task<string> ChallengeTitleAsync(int challengeId, CancellationToken token) =>
        await store.ScalarAsync<string>("""SELECT COALESCE("Title", '') FROM "GameChallenges" WHERE "Id" = @c""",
            token, ("c", challengeId)) ?? $"#{challengeId}";

    private sealed record SubCtx(string Team, string User, string Ip, string Ua, string Challenge);

    private async Task<SubCtx> ContextAsync(Submission sub, CancellationToken token)
    {
        var rows = await store.QueryAsync("""
                                          SELECT COALESCE(t."Name", ''), COALESCE(u."UserName", ''),
                                                 COALESCE(NULLIF(acsub.client_ip, ''), host(u."IP"), ''),
                                                 COALESCE(acsub.user_agent, ''),
                                                 COALESCE(gc."Title", '')
                                          FROM "Participations" p
                                          LEFT JOIN "Teams" t ON t."Id" = p."TeamId"
                                          LEFT JOIN "AspNetUsers" u ON u."Id" = CAST(@u AS uuid)
                                          LEFT JOIN "GameChallenges" gc ON gc."Id" = @c
                                          LEFT JOIN ac.sub acsub ON acsub.submission_id = @sid
                                          WHERE p."Id" = @p
                                          """,
            r => new SubCtx(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4)),
            token, ("p", sub.ParticipationId), ("c", sub.ChallengeId), ("u", sub.UserId), ("sid", sub.Id));

        return rows.Count > 0 ? rows[0] : new SubCtx("", "", "", "", "");
    }

    private async Task<string?> TeamOfParticipationAsync(int participationId, CancellationToken token) =>
        await store.ScalarAsync<string>("""
                                        SELECT t."Name" FROM "Participations" p
                                        JOIN "Teams" t ON t."Id" = p."TeamId"
                                        WHERE p."Id" = @p
                                        """, token, ("p", participationId));

    private async Task<AcAlertRow> RaiseAsync(int gameId, string rule, string level,
        int score, int subjectId, int challengeId, string title, JsonObject detail,
        CancellationToken token, bool allowAutoQuarantine = true)
    {
        var name = subjectId > 0
            ? await store.ScalarAsync<string>("""SELECT "Name" FROM "Teams" WHERE "Id" = @t""", token, ("t", subjectId))
            : "未知来源";

        var evidenceEntry = detail.DeepClone();
        evidenceEntry["ts"] = DateTimeOffset.UtcNow.ToString("O");
        var evidenceArr = new JsonArray(evidenceEntry).ToJsonString();

        var id = await store.ScalarAsync<long>("""
                                               INSERT INTO ac.alert (game_id, level, rule, subject_type, subject_id, subject_name, challenge_id, score, hit_count, title, detail, evidences, last_hit_at)
                                               VALUES (@g, @lv, @r, 1, @sid, CAST(@sn AS text), @cid, @sc, 1, @ti, @d::jsonb, @ev::jsonb, now())
                                               ON CONFLICT (game_id, rule, subject_type, subject_id, challenge_id) WHERE status = 0 DO NOTHING
                                               RETURNING id
                                               """, token,
            ("g", gameId), ("lv", level), ("r", rule), ("sid", subjectId), ("sn", name),
            ("cid", challengeId), ("sc", score), ("ti", title), ("d", detail.ToJsonString()), ("ev", evidenceArr));

        var isNew = id > 0;
        if (!isNew)
        {
            // 同规则 × 同对象 × 同题目已有未关闭告警 → 累加命中次数并追加证据，不丢失历史证据
            id = await store.ScalarAsync<long>("""
                                               UPDATE ac.alert
                                               SET score = LEAST(100, GREATEST(score, @sc) + 5),
                                                   hit_count = hit_count + 1,
                                                   title = @ti,
                                                   detail = @d::jsonb,
                                                   evidences = (
                                                       SELECT COALESCE(jsonb_agg(elem), '[]'::jsonb)
                                                       FROM (
                                                           SELECT elem
                                                           FROM jsonb_array_elements(COALESCE(ac.alert.evidences, '[]'::jsonb) || @ev::jsonb) WITH ORDINALITY AS t(elem, ord)
                                                           ORDER BY ord DESC
                                                           LIMIT 20
                                                       ) sub
                                                   ),
                                                   last_hit_at = now(),
                                                   updated_at = now()
                                               WHERE game_id = @g AND rule = @r AND subject_type = 1 AND subject_id = @sid
                                                 AND challenge_id = @cid AND status = 0
                                               RETURNING id
                                               """, token,
                ("g", gameId), ("r", rule), ("sid", subjectId), ("cid", challengeId),
                ("sc", score), ("ti", title), ("d", detail.ToJsonString()), ("ev", evidenceArr));
        }

        var row = new AcAlertRow
        {
            Id = id,
            GameId = gameId,
            Level = level,
            Rule = rule,
            SubjectType = 1,
            SubjectId = subjectId,
            SubjectName = name,
            ChallengeId = challengeId,
            Score = score,
            Title = title,
            Detail = detail,
            Status = 0,
            RaisedAt = DateTimeOffset.UtcNow.ToString("O")
        };

        if (allowAutoQuarantine && subjectId > 0)
            row.Quarantined = await quarantine.EvaluateAndTriggerAsync(row, token);

        if (isNew || row.Quarantined)
        {
            var push = new AcAlertPushDto(row.Id, row.GameId, row.Level, row.Rule, row.SubjectId,
                row.SubjectName ?? $"#{row.SubjectId}", row.Score, row.Title, row.Quarantined, row.RaisedAt);
            try
            {
                await monitorHub.Clients.Groups($"Game_{gameId}", "Monitors_Global")
                    .ReceivedAntiCheatAlert(push);
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "[AntiCheat] failed to push monitor alert {Id}", row.Id);
            }
        }

        logger.LogWarning("[AntiCheat] alert {Mode} {Rule} score={Score} team={Team} id={Id} quarantined={Q}",
            isNew ? "raised" : "updated", rule, score, subjectId, id, row.Quarantined);

        return row;
    }
}
