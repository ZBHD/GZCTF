using GZCTF.Middlewares;
using Microsoft.AspNetCore.Mvc;

namespace GZCTF.AntiCheat;

[ApiController]
[Route("api/admin/anticheat")]
[RequireMonitor]
public sealed class AcController(AcEnforcement enforcement, AcSettings settings, AcStore store) : ControllerBase
{
    public sealed record SettingItem(string Key, string Value);

    public sealed record HandleModel(string Action, string? Reason, Guid? UserId);

    private string Actor => User.Identity?.Name ?? "admin";

    [HttpGet("alerts")]
    public async Task<IActionResult> GetAlerts([FromQuery] int gameId, [FromQuery] int? status,
        CancellationToken token)
    {
        var rows = await enforcement.QueryAsync(gameId, status is null ? null : (short)status, 200, token);
        return Ok(new
        {
            pending = rows.Count(r => r.Status == 0),
            total = rows.Count,
            items = rows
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

        if (model.Action != AcActions.Ignore && model.Action != AcActions.Restore &&
            string.IsNullOrWhiteSpace(model.Reason))
            return BadRequest(new { message = "处置必须填写原因" });

        try
        {
            var resolution = await enforcement.HandleAsync(id, model.Action, model.Reason ?? "", Actor,
                model.UserId, token);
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

    [HttpPost("alerts/{id:long}/reopen")]
    [RequireAdmin]
    public async Task<IActionResult> Reopen(long id, CancellationToken token)
    {
        await enforcement.ReopenAsync(id, Actor, token);
        return Ok(new { ok = true });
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
            if (!key.StartsWith("rules.") && !key.StartsWith("limits.") && !key.StartsWith("alert."))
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
}
