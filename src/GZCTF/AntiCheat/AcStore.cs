using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace GZCTF.AntiCheat;

/// <summary>
/// 反作弊模块的数据库访问。全部走裸 Npgsql，避免给 AppDbContext 加一堆实体，
/// 也就不需要生成迁移；表结构由 <see cref="AcSchemaBootstrap"/> 启动时幂等建。
/// </summary>
public sealed class AcStore(AppDbContext context)
{
    private async Task<NpgsqlConnection> OpenAsync(CancellationToken token)
    {
        var conn = (NpgsqlConnection)context.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open)
            await conn.OpenAsync(token);
        return conn;
    }

    public async Task<int> ExecAsync(string sql, CancellationToken token, params (string Name, object? Value)[] args)
    {
        var conn = await OpenAsync(token);
        await using var cmd = new NpgsqlCommand(sql, conn);
        Bind(cmd, args);
        return await cmd.ExecuteNonQueryAsync(token);
    }

    public async Task<T?> ScalarAsync<T>(string sql, CancellationToken token,
        params (string Name, object? Value)[] args)
    {
        var conn = await OpenAsync(token);
        await using var cmd = new NpgsqlCommand(sql, conn);
        Bind(cmd, args);
        var raw = await cmd.ExecuteScalarAsync(token);
        if (raw is null or DBNull)
            return default;
        // Nullable<T> cannot be passed directly to Convert.ChangeType; convert to the underlying type.
        var targetType = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        return (T)Convert.ChangeType(raw, targetType);
    }

    public async Task<List<T>> QueryAsync<T>(string sql, Func<NpgsqlDataReader, T> map, CancellationToken token,
        params (string Name, object? Value)[] args)
    {
        var conn = await OpenAsync(token);
        await using var cmd = new NpgsqlCommand(sql, conn);
        Bind(cmd, args);
        var result = new List<T>();
        await using var reader = await cmd.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
            result.Add(map(reader));
        return result;
    }

    private static void Bind(NpgsqlCommand cmd, (string Name, object? Value)[] args)
    {
        foreach (var (name, value) in args)
            cmd.Parameters.Add(new NpgsqlParameter(name, value ?? DBNull.Value));
    }

    public static NpgsqlParameter Jsonb(string name, JsonNode? node) =>
        new(name, NpgsqlDbType.Jsonb) { Value = node?.ToJsonString() ?? "{}" };

    public static string ToJson(JsonNode? node) => node?.ToJsonString() ?? "{}";
}

/// <summary>配置快照，5 秒失效，改完立刻生效。</summary>
public sealed class AcSettings(IServiceScopeFactory factory)
{
    public sealed record Snapshot(Dictionary<string, JsonNode?> Values, DateTime LoadedAt)
    {
        public static readonly Snapshot Empty = new([], DateTime.MinValue);

        public bool Bool(string key, bool fallback = true) =>
            Values.TryGetValue(key, out var node) && node is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;

        public int Int(string key, int fallback) =>
            Values.TryGetValue(key, out var node) && node is JsonValue v && v.TryGetValue<int>(out var i) ? i : fallback;

        public string String(string key, string fallback = "") =>
            Values.TryGetValue(key, out var node) && node is JsonValue v && v.TryGetValue<string>(out var s)
                ? s
                : fallback;

        public HashSet<string> StringSet(string key, IEnumerable<string>? fallback = null)
        {
            if (Values.TryGetValue(key, out var node))
            {
                if (node is JsonArray arr)
                {
                    var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var item in arr)
                        if (item is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s))
                            set.Add(s.Trim());
                    return set;
                }

                if (node is JsonValue sv && sv.TryGetValue<string>(out var raw))
                {
                    return raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                }
            }

            return fallback is null
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : fallback.ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
    }

    private Snapshot _snapshot = Snapshot.Empty;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private async Task<T> WithStoreAsync<T>(Func<AcStore, Task<T>> fn)
    {
        await using var scope = factory.CreateAsyncScope();
        return await fn(scope.ServiceProvider.GetRequiredService<AcStore>());
    }

    public async Task<Snapshot> GetAsync(CancellationToken token = default)
    {
        var snap = _snapshot;
        if (DateTime.UtcNow - snap.LoadedAt < TimeSpan.FromSeconds(5))
            return snap;

        await _gate.WaitAsync(token);
        try
        {
            snap = _snapshot;
            if (DateTime.UtcNow - snap.LoadedAt < TimeSpan.FromSeconds(5))
                return snap;

            var rows = await WithStoreAsync(s => s.QueryAsync(
                "SELECT key, value::text FROM ac.setting",
                r => (r.GetString(0), r.GetString(1)), token));

            var dict = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
            foreach (var (key, json) in rows)
                dict[key] = JsonNode.Parse(json);

            _snapshot = new Snapshot(dict, DateTime.UtcNow);
            return _snapshot;
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<List<(string Key, string Json)>> ListAsync(CancellationToken token = default) =>
        WithStoreAsync(s => s.QueryAsync("SELECT key, value::text FROM ac.setting ORDER BY key",
            r => (r.GetString(0), r.GetString(1)), token));

    public Task<int> SetAsync(string key, string json, string? actor, CancellationToken token = default) =>
        WithStoreAsync(s => s.ExecAsync("""
                                        INSERT INTO ac.setting (key, value, updated_at, updated_by)
                                        VALUES (@k, @v::jsonb, now(), CAST(@u AS text))
                                        ON CONFLICT (key) DO UPDATE SET value = EXCLUDED.value, updated_at = now(), updated_by = EXCLUDED.updated_by
                                        """, token, ("k", key), ("v", json), ("u", actor)));

    public void Invalidate() => _snapshot = _snapshot with { LoadedAt = DateTime.MinValue };
}

/// <summary>启动时执行内嵌 DDL。</summary>
public sealed class AcSchemaBootstrap(IServiceScopeFactory factory, ILogger<AcSchemaBootstrap> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = factory.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<AcStore>();
            var asm = typeof(AcSchemaBootstrap).Assembly;
            var name = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("AntiCheat.AcSchema.sql", StringComparison.Ordinal));

            if (name is null)
            {
                logger.LogWarning("[AntiCheat] AcSchema.sql not found in assembly, skip bootstrap");
                return;
            }

            await using var stream = asm.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            var sql = await reader.ReadToEndAsync(cancellationToken);

            await store.ExecAsync(sql, cancellationToken);
            logger.LogInformation("[AntiCheat] schema ready");
        }
        catch (Exception e)
        {
            logger.LogError(e, "[AntiCheat] schema bootstrap failed; module disabled");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
