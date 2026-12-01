using Chat.Core.Interfaces;
using StackExchange.Redis;

namespace Chat.Infrastructure.Redis;

/// <summary>
/// Enforces idempotent sends via SET dedupe:{conv}:{sender}:{clientMsgId} = seq NX EX 600.
/// </summary>
public sealed class RedisDedupeStore : IDedupeStore
{
    public static readonly TimeSpan DedupeTtl = TimeSpan.FromMinutes(10);

    private readonly IConnectionMultiplexer _redis;

    public RedisDedupeStore(IConnectionMultiplexer redis)
    {
        _redis = redis;
    }

    public async ValueTask<long?> TryGetAsync(
        Guid conversationId,
        Guid senderId,
        Guid clientMsgId,
        CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();
        var value = await db.StringGetAsync(FormatKey(conversationId, senderId, clientMsgId));
        if (value.HasValue && value.TryParse(out long seq))
        {
            return seq;
        }

        return null;
    }

    public async ValueTask<(bool Inserted, long Seq)> TryRegisterAsync(
        Guid conversationId,
        Guid senderId,
        Guid clientMsgId,
        long seq,
        CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();
        var key = FormatKey(conversationId, senderId, clientMsgId);

        var inserted = await db.StringSetAsync(key, seq, DedupeTtl, When.NotExists);
        if (inserted)
        {
            return (true, seq);
        }

        var existing = await db.StringGetAsync(key);
        if (existing.HasValue && existing.TryParse(out long existingSeq))
        {
            return (false, existingSeq);
        }

        // Key expired between NX failure and GET; fall back to caller's seq.
        return (false, seq);
    }

    private static string FormatKey(Guid conversationId, Guid senderId, Guid clientMsgId) =>
        $"dedupe:{conversationId:N}:{senderId:N}:{clientMsgId:N}";
}
