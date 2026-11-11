using System.Text.Json.Nodes;
using GZCTF.Models.Data;

namespace GZCTF.AntiCheat;

/// <summary>
/// 检测核心。在判题之后调用，异常全吞，绝不影响选手提交结果。
/// 归属判定的权威来源是上游 GameInstances ⋈ FlagContexts（明文比对），
/// ac.flag 只是本地留痕，不承担判定。
/// </summary>
public sealed class AcDetector(AcStore store, AcSettings settings, ILogger<AcDetector> logger)
{
    /// <summary>记录交互事件（challenge_view / container_start），D01c 依赖它。</summary>
    public Task RecordInteractionAsync(int gameId, int participationId, int challengeId, string kind,
        JsonNode? payload = null, CancellationToken token = default) =>
        store.ExecAsync("""
                        INSERT INTO ac.event (game_id, participation_id, challenge_id, kind, payload)
                        VALUES (@g, @p, @c, @k, @d::jsonb)
                        """, token,
            ("g", gameId), ("p", participationId), ("c", challengeId), ("k", kind),
            ("d", payload?.ToJsonString() ?? "{}"));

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
                                  INSERT INTO ac.sub (submission_id, game_id, challenge_id, participation_id, team_id, user_id, ts, answer_hash, result)
                                  VALUES (@sid, @g, @c, @p, @t, CAST(@u AS uuid), CAST(@ts AS timestamptz), @h, CAST(@r AS smallint))
                                  ON CONFLICT (submission_id) DO NOTHING
                                  """, token,
                ("sid", sub.Id), ("g", sub.GameId), ("c", sub.ChallengeId), ("p", sub.ParticipationId),
                ("t", sub.TeamId), ("u", sub.UserId), ("ts", sub.SubmitTimeUtc.UtcDateTime),
                ("h", hash), ("r", (short)result));

            // D04 只统计错答；D01/D01b 与判定结果无关——交别人的 flag 在本题里必然判错
            if (result == 2 && cfg.Bool("rules.d04.enabled"))
            {
                var window = cfg.Int("rules.d04.window_minutes", 10);
                var threshold = cfg.Int("rules.d04.wrong_threshold", 20);
                var wrong = await store.ScalarAsync<long>("""
                                                          SELECT count(*) FROM ac.sub
                                                          WHERE game_id = @g AND participation_id = @p AND result = 2
                                                            AND ts >= now() - make_interval(mins => @m)
                                                          """, token,
                    ("g", sub.GameId), ("p", sub.ParticipationId), ("m", window));

                if (wrong >= threshold)
                    raised.Add(await RaiseAsync(sub.GameId, AcRules.D04, "yellow",
                        cfg.Int("rules.d04.score", 45), sub.TeamId,
                        $"队伍 {ctx.Team} 在 {window} 分钟内连续错答 {wrong} 次（题目 {ctx.Challenge}）",
                        new JsonObject
                        {
                            ["wrong_count"] = wrong,
                            ["window_minutes"] = window,
                            ["threshold"] = threshold,
                            ["challenge_id"] = sub.ChallengeId,
                            ["submission_id"] = sub.Id,
                            ["team"] = ctx.Team,
                            ["user"] = ctx.User,
                            ["ip"] = ctx.Ip,
                            ["challenge"] = ctx.Challenge,
                            ["answer"] = sub.Answer
                        }, token));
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

            var ownerRow = owners.Count > 0 ? owners[0] : null;
            var owner = ownerRow?.P;

            await store.ExecAsync("""
                                  INSERT INTO ac.flag (game_id, challenge_id, participation_id, flag_hash)
                                  VALUES (@g, @c, CAST(@p AS int), @h)
                                  ON CONFLICT (game_id, challenge_id, flag_hash) DO NOTHING
                                  """, token,
                ("g", sub.GameId), ("c", sub.ChallengeId), ("p", owner), ("h", hash));

            if (owner is { } src && src != sub.ParticipationId && cfg.Bool("rules.d01.enabled"))
            {
                var srcTeam = await TeamOfParticipationAsync(src, token);
                raised.Add(await RaiseAsync(sub.GameId, AcRules.D01, "red",
                    cfg.Int("rules.d01.score", 93), sub.TeamId,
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
                        ["ip"] = ctx.Ip,
                        ["challenge"] = ctx.Challenge,
                        ["answer"] = sub.Answer
                    }, token));
            }

            if (cross.Count > 0 && cfg.Bool("rules.d01b.enabled"))
            {
                var otherTitle = await ChallengeTitleAsync(cross[0].C, token);
                raised.Add(await RaiseAsync(sub.GameId, AcRules.D01B, "red",
                    cfg.Int("rules.d01b.score", 85), sub.TeamId,
                    $"队伍 {ctx.Team} 用题目 {otherTitle} 的 flag 通过了题目 {ctx.Challenge}",
                    new JsonObject
                    {
                        ["challenge_id"] = sub.ChallengeId,
                        ["other_challenge_id"] = cross[0].C,
                        ["source_team_id"] = cross[0].T,
                        ["flag_hash"] = hash,
                        ["submission_id"] = sub.Id,
                        ["team"] = ctx.Team,
                        ["user"] = ctx.User,
                        ["ip"] = ctx.Ip,
                        ["challenge"] = ctx.Challenge,
                        ["answer"] = sub.Answer
                    }, token));
            }

            if (result == 1 && ctype <= 1 && owner is null && cross.Count == 0 && cfg.Bool("rules.d01c.enabled"))
            {
                var interactions = await store.ScalarAsync<long>("""
                                                                 SELECT count(*) FROM ac.event
                                                                 WHERE game_id = @g AND participation_id = @p AND challenge_id = @c
                                                                 """, token,
                    ("g", sub.GameId), ("p", sub.ParticipationId), ("c", sub.ChallengeId));

                var subs = await store.ScalarAsync<long>("""
                                                         SELECT count(*) FROM ac.sub
                                                         WHERE game_id = @g AND participation_id = @p AND challenge_id = @c
                                                         """, token,
                    ("g", sub.GameId), ("p", sub.ParticipationId), ("c", sub.ChallengeId));

                if (interactions == 0 && subs == 1)
                    raised.Add(await RaiseAsync(sub.GameId, AcRules.D01C, "red",
                        cfg.Int("rules.d01c.score", 87), sub.TeamId,
                        $"队伍 {ctx.Team} 未查看题目、未下载附件，一次提交即通过静态题 {ctx.Challenge}",
                        new JsonObject
                        {
                            ["challenge_id"] = sub.ChallengeId,
                            ["prior_interactions"] = 0,
                            ["submissions"] = 1,
                            ["submission_id"] = sub.Id,
                            ["team"] = ctx.Team,
                            ["user"] = ctx.User,
                            ["ip"] = ctx.Ip,
                            ["challenge"] = ctx.Challenge,
                            ["answer"] = sub.Answer
                        }, token));
            }
        }
        catch (Exception e)
        {
            logger.LogError(e, "[AntiCheat] inspect failed for submission {Id}", sub.Id);
        }

        return raised;
    }

    private async Task<string> ChallengeTitleAsync(int challengeId, CancellationToken token) =>
        await store.ScalarAsync<string>("""SELECT COALESCE("Title", '') FROM "GameChallenges" WHERE "Id" = @c""",
            token, ("c", challengeId)) ?? $"#{challengeId}";

    private sealed record SubCtx(string Team, string User, string Ip, string Challenge);

    private async Task<SubCtx> ContextAsync(Submission sub, CancellationToken token)
    {
        var rows = await store.QueryAsync("""
                                          SELECT COALESCE(t."Name", ''), COALESCE(u."UserName", ''),
                                                 COALESCE(host(u."IP"), ''), COALESCE(gc."Title", '')
                                          FROM "Participations" p
                                          LEFT JOIN "Teams" t ON t."Id" = p."TeamId"
                                          LEFT JOIN "AspNetUsers" u ON u."Id" = CAST(@u AS uuid)
                                          LEFT JOIN "GameChallenges" gc ON gc."Id" = @c
                                          WHERE p."Id" = @p
                                          """,
            r => new SubCtx(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)),
            token, ("p", sub.ParticipationId), ("c", sub.ChallengeId), ("u", sub.UserId));

        return rows.Count > 0 ? rows[0] : new SubCtx("", "", "", "");
    }

    private async Task<string?> TeamOfParticipationAsync(int participationId, CancellationToken token) =>
        await store.ScalarAsync<string>("""
                                        SELECT t."Name" FROM "Participations" p
                                        JOIN "Teams" t ON t."Id" = p."TeamId"
                                        WHERE p."Id" = @p
                                        """, token, ("p", participationId));

    private async Task<AcAlertRow> RaiseAsync(int gameId, string rule, string level,
        int score, int subjectId, string title, JsonObject detail, CancellationToken token)
    {
        var name = await store.ScalarAsync<string>("""SELECT "Name" FROM "Teams" WHERE "Id" = @t""", token,
            ("t", subjectId));

        var id = await store.ScalarAsync<long>("""
                                               INSERT INTO ac.alert (game_id, level, rule, subject_type, subject_id, subject_name, score, title, detail)
                                               VALUES (@g, @lv, @r, 1, @sid, CAST(@sn AS text), @sc, @ti, @d::jsonb)
                                               ON CONFLICT (game_id, rule, subject_type, subject_id) WHERE status = 0 DO NOTHING
                                               RETURNING id
                                               """, token,
            ("g", gameId), ("lv", level), ("r", rule), ("sid", subjectId), ("sn", name),
            ("sc", score), ("ti", title), ("d", detail.ToJsonString()));

        if (id == 0)
        {
            // 同规则同对象已有未关闭告警 → 只抬分，不重复弹窗
            await store.ExecAsync("""
                                  UPDATE ac.alert
                                  SET score = GREATEST(score, @sc), title = @ti, detail = @d::jsonb, updated_at = now()
                                  WHERE game_id = @g AND rule = @r AND subject_type = 1 AND subject_id = @sid AND status = 0
                                  """, token,
                ("g", gameId), ("r", rule), ("sid", subjectId), ("sc", score), ("ti", title),
                ("d", detail.ToJsonString()));

            return new AcAlertRow
            {
                GameId = gameId, Rule = rule, Level = level, Score = score, SubjectType = 1,
                SubjectId = subjectId, SubjectName = name, Title = title, Detail = detail
            };
        }

        logger.LogWarning("[AntiCheat] alert raised {Rule} score={Score} team={Team} id={Id}",
            rule, score, subjectId, id);

        return new AcAlertRow
        {
            Id = id, GameId = gameId, Level = level, Rule = rule, SubjectType = 1, SubjectId = subjectId,
            SubjectName = name, Score = score, Title = title, Detail = detail, Status = 0,
            RaisedAt = DateTimeOffset.UtcNow.ToString("O")
        };
    }
}
