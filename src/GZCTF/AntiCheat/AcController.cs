using System.Text;
using GZCTF.Middlewares;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GZCTF.AntiCheat;

[ApiController]
[Route("api/admin/anticheat")]
[RequireMonitor]
public sealed class AcController(
    AcEnforcement enforcement,
    AcDetector detector,
    AcQuarantineService quarantine,
    AcSettings settings,
    AcStore store) : ControllerBase
{
    public sealed record SettingItem(string Key, string Value);

    public sealed record HandleModel(
        string Action,
        string? Reason,
        Guid? UserId,
        Guid[]? UserIds = null,
        bool IncludeSourceTeam = false,
        bool BroadcastNotice = false);

    public sealed record BatchHandleModel(
        long[] AlertIds,
        string Action,
        string? Reason,
        bool IncludeSourceTeam = false,
        bool BroadcastNotice = false);

    public sealed record WhitelistCreateModel(int GameId, string Kind, string Target, string? Note);

    public sealed record PortScanReportModel(string SrcIp, int[] Ports, int HitCount = 1, string? Sample = null,
        int? GameId = null);

    private string Actor => User.Identity?.Name ?? "admin";

    [HttpGet("alerts")]
    public async Task<IActionResult> GetAlerts(
        [FromQuery] int? gameId,
        [FromQuery] int? status,
        [FromQuery] string? level,
        [FromQuery] string? rules,
        [FromQuery] int? challengeId,
        [FromQuery] string? q,
        [FromQuery] bool? quarantined,
        [FromQuery] string? sort,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken token = default)
    {
        var ruleArr = string.IsNullOrWhiteSpace(rules)
            ? null
            : rules.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var res = await enforcement.QueryPagedAsync(
            gameId, status is null ? null : (short)status, level, ruleArr, challengeId, q, quarantined, sort,
            page, pageSize, token);

        return Ok(new
        {
            pending = res.Pending,
            quarantinedCount = res.QuarantinedCount,
            total = res.Total,
            page = Math.Max(1, page),
            pageSize = Math.Clamp(pageSize, 1, 200),
            items = res.Items
        });
    }

    /// <summary>管理员顶栏全局汇总：待处理告警数、隔离中队伍数与最近高优未处理告警。</summary>
    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary([FromQuery] int? gameId, CancellationToken token = default)
    {
        var res = await enforcement.QueryPagedAsync(gameId, 0, null, null, null, null, null, "score", 1, 10, token);
        return Ok(new
        {
            pending = res.Pending,
            quarantinedCount = res.QuarantinedCount,
            recent = res.Items
        });
    }

    [HttpPost("alerts/{id:long}/ack")]
    public async Task<IActionResult> Ack(long id, CancellationToken token)
    {
        var ok = await enforcement.AckAsync(id, Actor, token);
        return ok ? Ok(new { ackBy = Actor }) : Conflict(new { message = "已被其他管理员接管" });
    }

    [HttpPost("alerts/{id:long}/handle")]
    public async Task<IActionResult> Handle(long id, [FromBody] HandleModel model, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(model.Action))
            return BadRequest(new { message = "action required" });

        if (model.Action is not (AcActions.Ignore or AcActions.Restore or AcActions.Release) &&
            string.IsNullOrWhiteSpace(model.Reason))
            return BadRequest(new { message = "处置必须填写原因" });

        try
        {
            var userIds = model.UserIds is { Length: > 0 }
                ? model.UserIds
                : model.UserId is { } uid
                    ? [uid]
                    : null;

            var resolution = await enforcement.HandleAsync(id, model.Action, model.Reason ?? "", Actor,
                userIds, model.IncludeSourceTeam, model.BroadcastNotice, token);
            var alert = await enforcement.GetAsync(id, token);
            return Ok(new { resolution, alert });
        }
        catch (InvalidOperationException)
        {
            return NotFound(new { message = "告警不存在" });
        }
        catch (ArgumentException e)
        {
            return BadRequest(new { message = e.Message });
        }
    }

    [HttpPost("alerts/batch-handle")]
    public async Task<IActionResult> BatchHandle([FromBody] BatchHandleModel model, CancellationToken token)
    {
        if (model.AlertIds is null || model.AlertIds.Length == 0)
            return BadRequest(new { message = "请至少选择一条告警" });

        if (string.IsNullOrWhiteSpace(model.Action))
            return BadRequest(new { message = "action required" });

        if (model.Action is not (AcActions.Ignore or AcActions.Restore or AcActions.Release) &&
            string.IsNullOrWhiteSpace(model.Reason))
            return BadRequest(new { message = "批量处置必须填写原因" });

        var result = await enforcement.BatchHandleAsync(model.AlertIds, model.Action, model.Reason ?? "", Actor,
            model.IncludeSourceTeam, model.BroadcastNotice, token);
        return Ok(result);
    }

    [HttpGet("alerts/{id:long}/logs")]
    public async Task<IActionResult> GetLogs(long id, CancellationToken token)
    {
        try
        {
            return Ok(await enforcement.LogsAsync(id, token));
        }
        catch (InvalidOperationException)
        {
            return NotFound(new { message = "告警不存在" });
        }
    }

    [HttpGet("alerts/{id:long}/export")]
    public async Task<IActionResult> Export(long id, [FromQuery] string format = "md", CancellationToken token = default)
    {
        try
        {
            if (string.Equals(format, "json", StringComparison.OrdinalIgnoreCase))
            {
                var logs = await enforcement.LogsAsync(id, token);
                var bytes = Encoding.UTF8.GetBytes(logs.ToJsonString());
                return File(bytes, "application/json; charset=utf-8", $"anticheat-AC-{id}.json");
            }

            var md = await enforcement.ExportMarkdownAsync(id, token);
            return File(Encoding.UTF8.GetBytes(md), "text/markdown; charset=utf-8", $"anticheat-AC-{id}.md");
        }
        catch (InvalidOperationException)
        {
            return NotFound(new { message = "告警不存在" });
        }
    }

    [HttpPost("alerts/{id:long}/reopen")]
    [RequireAdmin]
    public async Task<IActionResult> Reopen(long id, CancellationToken token)
    {
        await enforcement.ReopenAsync(id, Actor, token);
        return Ok(new { ok = true });
    }

    [HttpGet("whitelist")]
    public async Task<IActionResult> GetWhitelist([FromQuery] int? gameId, CancellationToken token) =>
        Ok(await quarantine.ListWhitelistAsync(gameId, token));

    [HttpPost("whitelist")]
    [RequireAdmin]
    public async Task<IActionResult> AddWhitelist([FromBody] WhitelistCreateModel model, CancellationToken token)
    {
        if (model.Kind is not ("team" or "user" or "ip_cidr") || string.IsNullOrWhiteSpace(model.Target))
            return BadRequest(new { message = "kind 必须是 team/user/ip_cidr 且 target 不能为空" });

        var id = await quarantine.AddWhitelistAsync(model.GameId, model.Kind, model.Target, model.Note, Actor, token);
        return Ok(new { id });
    }

    [HttpDelete("whitelist/{id:long}")]
    [RequireAdmin]
    public async Task<IActionResult> DeleteWhitelist(long id, CancellationToken token)
    {
        var n = await quarantine.RemoveWhitelistAsync(id, token);
        return n > 0 ? Ok(new { ok = true }) : NotFound();
    }

    [HttpGet("settings")]
    public async Task<IActionResult> GetSettings(CancellationToken token)
    {
        var items = await settings.ListAsync(token);
        return Ok(items.Select(i => new SettingItem(i.Key, i.Json)));
    }

    private static string NormalizeJson(string raw)
    {
        try
        {
            System.Text.Json.Nodes.JsonNode.Parse(raw);
            return raw;
        }
        catch
        {
            return System.Text.Json.JsonSerializer.Serialize(raw);
        }
    }

    [HttpPut("settings")]
    [RequireAdmin]
    public async Task<IActionResult> PutSettings([FromBody] List<SettingItem> items, CancellationToken token)
    {
        foreach (var (key, json) in items.Select(i => (i.Key, i.Value)))
        {
            // 只允许已知前缀，防止写坏别的表结构
            if (!key.StartsWith("rules.") && !key.StartsWith("limits.") && !key.StartsWith("alert.") &&
                !key.StartsWith("quarantine.") && !key.StartsWith("honeypot."))
                return BadRequest(new { message = $"非法配置键: {key}" });

            await settings.SetAsync(key, NormalizeJson(json), Actor, token);
        }

        settings.Invalidate();
        return Ok(new { updated = items.Count });
    }

    [HttpGet("stats")]
    public async Task<IActionResult> GetStats([FromQuery] int gameId, CancellationToken token)
    {
        var byRule = await store.QueryAsync("""
                                            SELECT rule, level, count(*)::int, max(score)
                                            FROM ac.alert WHERE game_id = @g
                                            GROUP BY rule, level ORDER BY rule
                                            """, r => new { rule = r.GetString(0), level = r.GetString(1), count = r.GetInt32(2), max = r.GetInt32(3) },
            token, ("g", gameId));

        var subs = await store.ScalarAsync<long>(
            """SELECT count(*) FROM ac.sub WHERE game_id = @g""", token, ("g", gameId));

        return Ok(new { submissions = subs, byRule });
    }

    /// <summary>
    /// 蜜罐端口服务内部回调接口（D05）。使用 X-Ac-Honeypot-Secret 与配置密钥比对鉴权。
    /// </summary>
    [AllowAnonymous]
    [HttpPost("internal/portscan")]
    public async Task<IActionResult> ReportPortScan([FromBody] PortScanReportModel model, CancellationToken token)
    {
        var cfg = await settings.GetAsync(token);
        var expected = cfg.String("honeypot.shared_secret", "");
        if (string.IsNullOrWhiteSpace(expected))
            expected = Environment.GetEnvironmentVariable("GZCTF_AC_HONEYPOT_SECRET") ?? "";

        var provided = Request.Headers["X-Ac-Honeypot-Secret"].ToString();
        if (string.IsNullOrWhiteSpace(expected) || !string.Equals(expected, provided, StringComparison.Ordinal))
            return Unauthorized(new { message = "invalid honeypot secret" });

        if (string.IsNullOrWhiteSpace(model.SrcIp) || model.Ports is null || model.Ports.Length == 0)
            return BadRequest(new { message = "srcIp and ports required" });

        var result = await detector.HandlePortScanAsync(model.SrcIp, model.Ports, Math.Max(1, model.HitCount),
            model.Sample, model.GameId, token);
        return Ok(result);
    }
}
