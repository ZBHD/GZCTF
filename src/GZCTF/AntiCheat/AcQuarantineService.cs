using System.Net;
using GZCTF.Hubs;
using GZCTF.Hubs.Clients;
using GZCTF.Repositories.Interface;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace GZCTF.AntiCheat;

/// <summary>
/// 风控隔离（Quarantine）、白名单匹配与选手端实时提醒服务。
/// </summary>
public sealed class AcQuarantineService(
    AcStore store,
    AcSettings settings,
    AppDbContext db,
    IServiceProvider serviceProvider,
    IHubContext<UserHub, IUserClient> userHub,
    IMemoryCache cache,
    ILogger<AcQuarantineService> logger)
{
    private const string WhitelistCacheKey = "ac:whitelist:all";

    private static string TeamQuarantineKey(int gameId, int teamId) => $"ac:q:{gameId}:t:{teamId}";

    public async Task<List<AcWhitelistRow>> ListWhitelistAsync(int? gameId = null, CancellationToken token = default)
    {
        var sql = """
                  SELECT id, game_id, kind, target, note, created_by, created_at::text
                  FROM ac.whitelist
                  """;
        var args = new List<(string, object?)>();
        if (gameId is { } g)
        {
            sql += " WHERE game_id = 0 OR game_id = @g";
            args.Add(("g", g));
        }

        sql += " ORDER BY id DESC";
        return await store.QueryAsync(sql, r => new AcWhitelistRow
        {
            Id = r.GetInt64(0),
            GameId = r.GetInt32(1),
            Kind = r.GetString(2),
            Target = r.GetString(3),
            Note = r.IsDBNull(4) ? null : r.GetString(4),
            CreatedBy = r.IsDBNull(5) ? null : r.GetString(5),
            CreatedAt = r.GetString(6)
        }, token, args.ToArray());
    }

    public async Task<long> AddWhitelistAsync(int gameId, string kind, string target, string? note, string actor,
        CancellationToken token = default)
    {
        var id = await store.ScalarAsync<long>("""
                                               INSERT INTO ac.whitelist (game_id, kind, target, note, created_by)
                                               VALUES (@g, @k, @t, CAST(@n AS text), @a)
                                               ON CONFLICT (game_id, kind, target) DO UPDATE
                                                   SET note = EXCLUDED.note, created_by = EXCLUDED.created_by
                                               RETURNING id
                                               """, token,
            ("g", gameId), ("k", kind.Trim().ToLowerInvariant()), ("t", target.Trim()), ("n", note), ("a", actor));
        cache.Remove(WhitelistCacheKey);
        return id;
    }

    public async Task<int> RemoveWhitelistAsync(long id, CancellationToken token = default)
    {
        var n = await store.ExecAsync("DELETE FROM ac.whitelist WHERE id = @id", token, ("id", id));
        cache.Remove(WhitelistCacheKey);
        return n;
    }

    private async Task<List<AcWhitelistRow>> GetCachedWhitelistAsync(CancellationToken token)
    {
        if (cache.TryGetValue(WhitelistCacheKey, out List<AcWhitelistRow>? cached) && cached is not null)
            return cached;

        var rows = await ListWhitelistAsync(null, token);
        cache.Set(WhitelistCacheKey, rows, TimeSpan.FromSeconds(5));
        return rows;
    }

    public async Task<bool> IsSubjectWhitelistedAsync(int gameId, int teamId, Guid? userId,
        CancellationToken token = default)
    {
        var rows = await GetCachedWhitelistAsync(token);
        var teamStr = teamId.ToString();
        var userStr = userId?.ToString();

        return rows.Any(r =>
            (r.GameId == 0 || r.GameId == gameId) &&
            ((r.Kind == "team" && string.Equals(r.Target, teamStr, StringComparison.OrdinalIgnoreCase)) ||
             (r.Kind == "user" && userStr is not null &&
              string.Equals(r.Target, userStr, StringComparison.OrdinalIgnoreCase))));
    }

    public async Task<bool> IsIpWhitelistedAsync(int gameId, string? ip, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(ip) || !IPAddress.TryParse(ip.Trim(), out var addr))
            return false;

        var rows = await GetCachedWhitelistAsync(token);
        foreach (var r in rows)
        {
            if (r.GameId != 0 && r.GameId != gameId)
                continue;
            if (!string.Equals(r.Kind, "ip_cidr", StringComparison.OrdinalIgnoreCase))
                continue;
            if (MatchIpOrCidr(addr, r.Target))
                return true;
        }

        return false;
    }

    private static bool MatchIpOrCidr(IPAddress ip, string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return false;

        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();

        if (!pattern.Contains('/'))
        {
            if (!IPAddress.TryParse(pattern.Trim(), out var exact))
                return false;
            if (exact.IsIPv4MappedToIPv6)
                exact = exact.MapToIPv4();
            return exact.Equals(ip);
        }

        var parts = pattern.Split('/', 2);
        if (!IPAddress.TryParse(parts[0].Trim(), out var network) || !int.TryParse(parts[1].Trim(), out var prefix))
            return false;

        if (network.IsIPv4MappedToIPv6)
            network = network.MapToIPv4();

        if (ip.AddressFamily != network.AddressFamily)
            return false;

        var ipBytes = ip.GetAddressBytes();
        var netBytes = network.GetAddressBytes();
        var maxBits = ipBytes.Length * 8;
        if (prefix < 0 || prefix > maxBits)
            return false;

        var fullBytes = prefix / 8;
        var remBits = prefix % 8;

        for (var i = 0; i < fullBytes; i++)
            if (ipBytes[i] != netBytes[i])
                return false;

        if (remBits > 0)
        {
            var mask = (byte)(0xFF << (8 - remBits));
            if ((ipBytes[fullBytes] & mask) != (netBytes[fullBytes] & mask))
                return false;
        }

        return true;
    }

    /// <summary>查询队伍当前是否处于风控隔离态（5s 缓存，变更立即可失效）。</summary>
    public async Task<AcQuarantineStatus> GetTeamStatusAsync(int gameId, int teamId,
        CancellationToken token = default)
    {
        var key = TeamQuarantineKey(gameId, teamId);
        if (cache.TryGetValue(key, out AcQuarantineStatus? cached) && cached is not null)
            return cached;

        var cfg = await settings.GetAsync(token);
        var contactHint = cfg.String("quarantine.contact_hint",
            "您的队伍已被反作弊系统检测异常，当前比赛操作已暂停，请等待工作人员核查处理。");

        var rows = await store.QueryAsync("""
                                          SELECT alert_id, rule, reason, triggered_at::text
                                          FROM ac.quarantine
                                          WHERE game_id = @g AND subject_type = 1 AND subject_id = @sid AND status = 1
                                          LIMIT 1
                                          """,
            r => new AcQuarantineStatus
            {
                Quarantined = true,
                AlertId = r.IsDBNull(0) ? null : r.GetInt64(0),
                Rule = r.GetString(1),
                Reason = r.GetString(2),
                TriggeredAt = r.GetString(3),
                ContactHint = contactHint
            }, token, ("g", gameId), ("sid", teamId.ToString()));

        var result = rows.Count > 0
            ? rows[0]
            : new AcQuarantineStatus { Quarantined = false, ContactHint = contactHint };

        cache.Set(key, result, TimeSpan.FromSeconds(5));
        return result;
    }

    /// <summary>评估一条告警是否达到自动隔离条件；达到则按队伍执行自动隔离。</summary>
    public async Task<bool> EvaluateAndTriggerAsync(AcAlertRow alert, CancellationToken token = default)
    {
        var cfg = await settings.GetAsync(token);
        if (!cfg.Bool("quarantine.enabled", true))
            return false;

        // D04 明确仅告警限速 + 弹窗提醒，不进入全屏隔离
        if (string.Equals(alert.Rule, AcRules.D04, StringComparison.OrdinalIgnoreCase))
            return false;

        var autoRules = cfg.StringSet("quarantine.auto_rules", [AcRules.D01, AcRules.D05]);
        var scoreThreshold = cfg.Int("quarantine.score_threshold", 90);

        var shouldTrigger = autoRules.Contains(alert.Rule) ||
                            (scoreThreshold > 0 && alert.Score >= scoreThreshold);

        if (!shouldTrigger)
            return false;

        return await QuarantineTeamAsync(alert.GameId, alert.SubjectId, alert.Id, alert.Rule, alert.Title, "system",
            token);
    }

    /// <summary>对队伍执行风控隔离（写 ac.quarantine + 销毁活跃容器 + 实时推送前端切换拦截页）。</summary>
    public async Task<bool> QuarantineTeamAsync(int gameId, int teamId, long? alertId, string rule, string reason,
        string triggeredBy, CancellationToken token = default)
    {
        var cfg = await settings.GetAsync(token);
        var contactHint = cfg.String("quarantine.contact_hint",
            "您的队伍已被反作弊系统检测异常，当前比赛操作已暂停，请等待工作人员核查处理。");

        await store.ExecAsync("""
                              INSERT INTO ac.quarantine (game_id, subject_type, subject_id, alert_id, rule, reason, status, triggered_by)
                              VALUES (@g, 1, @sid, @aid, @r, @rs, 1, @tb)
                              ON CONFLICT (game_id, subject_type, subject_id) WHERE status = 1
                              DO UPDATE SET alert_id = COALESCE(EXCLUDED.alert_id, ac.quarantine.alert_id),
                                            rule = EXCLUDED.rule,
                                            reason = EXCLUDED.reason
                              """, token,
            ("g", gameId), ("sid", teamId.ToString()), ("aid", alertId), ("r", rule), ("rs", reason),
            ("tb", triggeredBy));

        cache.Remove(TeamQuarantineKey(gameId, teamId));

        if (cfg.Bool("quarantine.destroy_containers", true))
            await DestroyTeamContainersAsync(gameId, teamId, token);

        var now = DateTimeOffset.UtcNow.ToString("O");
        try
        {
            await userHub.Clients.Group($"Game_{gameId}_Team_{teamId}")
                .ReceivedAntiCheatQuarantine(new AcQuarantinePushDto(gameId, true, alertId, rule, now, contactHint));
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "[AntiCheat] failed to push quarantine event for team {TeamId}", teamId);
        }

        logger.LogWarning("[AntiCheat] team {TeamId} quarantined in game {GameId} by {Actor} (rule={Rule}, alert={AlertId})",
            teamId, gameId, triggeredBy, rule, alertId);
        return true;
    }

    /// <summary>解除队伍风控隔离并实时通知前端恢复比赛操作。</summary>
    public async Task<int> ReleaseTeamAsync(int gameId, int teamId, string actor, string note,
        short resolvedStatus = 2, CancellationToken token = default, long? expectedAlertId = null)
    {
        // 只允许由当前隔离记录对应的告警解除隔离；忽略低优告警不得顺带放行其他高风险案件。
        var n = await store.ExecAsync("""
                                      UPDATE ac.quarantine
                                      SET status = @st, resolved_by = @a, resolved_at = now(), resolve_note = @note
                                      WHERE game_id = @g AND subject_type = 1 AND subject_id = @sid AND status = 1
                                        AND (@aid IS NULL OR alert_id = @aid)
                                      """, token,
            ("st", resolvedStatus), ("a", actor), ("note", note), ("g", gameId), ("sid", teamId.ToString()),
            ("aid", expectedAlertId));

        cache.Remove(TeamQuarantineKey(gameId, teamId));

        if (n > 0)
        {
            try
            {
                await userHub.Clients.Group($"Game_{gameId}_Team_{teamId}")
                    .ReceivedAntiCheatQuarantine(new AcQuarantinePushDto(gameId, false, null, null, null, ""));
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "[AntiCheat] failed to push quarantine release for team {TeamId}", teamId);
            }
        }

        return n;
    }

    /// <summary>向目标队伍推送小弹窗警告提醒（D04 限速提醒 / 裁判手动警告）。</summary>
    public async Task SendWarningAsync(int gameId, int teamId, string rule, string title, string message,
        CancellationToken token = default)
    {
        try
        {
            await userHub.Clients.Group($"Game_{gameId}_Team_{teamId}")
                .ReceivedAntiCheatWarning(new AcWarningPushDto(gameId, rule, title, message,
                    DateTimeOffset.UtcNow.ToString("O")));
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "[AntiCheat] failed to push warning for team {TeamId}", teamId);
        }
    }

    private async Task DestroyTeamContainersAsync(int gameId, int teamId, CancellationToken token)
    {
        try
        {
            var instances = await db.GameInstances
                .Include(gi => gi.Container)
                .Include(gi => gi.Participation)
                .Where(gi => gi.Participation.GameId == gameId &&
                             gi.Participation.TeamId == teamId &&
                             gi.Container != null)
                .ToListAsync(token);

            if (instances.Count == 0)
                return;

            var containerRepository = serviceProvider.GetService<IContainerRepository>();
            if (containerRepository is null)
                return;

            foreach (var inst in instances)
            {
                if (inst.Container is not null)
                    await containerRepository.DestroyContainer(inst.Container, token);
            }
        }
        catch (Exception e)
        {
            logger.LogError(e, "[AntiCheat] failed to destroy containers for quarantined team {TeamId}", teamId);
        }
    }
}
