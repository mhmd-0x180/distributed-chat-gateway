using Chat.Core.Interfaces;
using StackExchange.Redis;

namespace Chat.Infrastructure.Redis;

/// <summary>
/// Stores presence:{userId} = nodeId with a 30s TTL.
/// Heartbeats refresh active users in pipelined batches rather than one round trip per user.
/// </summary>
public sealed class RedisPresenceStore : IPresenceStore
{
    public static readonly TimeSpan PresenceTtl = TimeSpan.FromSeconds(30);
    private const int PipelineChunkSize = 512;

    // Conditional delete avoids a stale disconnect on node-1 wiping a faster reconnect on node-2.
    private const string ConditionalDeleteLua =
        "if redis.call('get', KEYS[1]) == ARGV[1] then return redis.call('del', KEYS[1]) else return 0 end";

    private readonly IConnectionMultiplexer _redis;

    public RedisPresenceStore(IConnectionMultiplexer redis)
    {
        _redis = redis;
    }

    public async ValueTask SetOnlineAsync(Guid userId, string nodeId, CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();
        await db.StringSetAsync(FormatKey(userId), nodeId, PresenceTtl);
    }

    public async ValueTask SetOfflineAsync(Guid userId, string nodeId, CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();
        await db.ScriptEvaluateAsync(
            ConditionalDeleteLua,
            new RedisKey[] { FormatKey(userId) },
            new RedisValue[] { nodeId });
    }

    public async ValueTask<string?> GetNodeIdAsync(Guid userId, CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();
        var value = await db.StringGetAsync(FormatKey(userId));
        return value.HasValue ? value.ToString() : null;
    }

    public async ValueTask RefreshBatchAsync(IReadOnlyCollection<Guid> userIds, string nodeId, CancellationToken ct = default)
    {
        if (userIds.Count == 0)
        {
            return;
        }

        var db = _redis.GetDatabase();
        var tasks = new List<Task>(Math.Min(userIds.Count, PipelineChunkSize));
        var batch = db.CreateBatch();
        var countInBatch = 0;

        foreach (var userId in userIds)
        {
            ct.ThrowIfCancellationRequested();
            tasks.Add(batch.StringSetAsync(FormatKey(userId), nodeId, PresenceTtl));
            countInBatch++;

            if (countInBatch >= PipelineChunkSize)
            {
                batch.Execute();
                await Task.WhenAll(tasks);
                tasks.Clear();
                batch = db.CreateBatch();
                countInBatch = 0;
            }
        }

        if (countInBatch > 0)
        {
            batch.Execute();
            await Task.WhenAll(tasks);
        }
    }

    public async ValueTask RemoveBatchAsync(IReadOnlyCollection<Guid> userIds, string nodeId, CancellationToken ct = default)
    {
        if (userIds.Count == 0)
        {
            return;
        }

        var db = _redis.GetDatabase();
        var tasks = new List<Task>(Math.Min(userIds.Count, PipelineChunkSize));
        var batch = db.CreateBatch();
        var countInBatch = 0;

        foreach (var userId in userIds)
        {
            tasks.Add(batch.ScriptEvaluateAsync(
                ConditionalDeleteLua,
                new RedisKey[] { FormatKey(userId) },
                new RedisValue[] { nodeId }));
            countInBatch++;

            if (countInBatch >= PipelineChunkSize)
            {
                batch.Execute();
                await Task.WhenAll(tasks);
                tasks.Clear();
                batch = db.CreateBatch();
                countInBatch = 0;
            }
        }

        if (countInBatch > 0)
        {
            batch.Execute();
            await Task.WhenAll(tasks);
        }
    }

    private static string FormatKey(Guid userId) => $"presence:{userId:N}";
}
