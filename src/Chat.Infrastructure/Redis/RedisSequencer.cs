using System.Collections.Concurrent;
using Chat.Core.Interfaces;
using StackExchange.Redis;

namespace Chat.Infrastructure.Redis;

/// <summary>
/// Generates strictly monotonic per-conversation sequence numbers via Redis INCR.
/// Caches pre-encoded RedisKey instances per conversation to eliminate string allocations on the hot path.
/// </summary>
public sealed class RedisSequencer : ISequencer
{
    private readonly IConnectionMultiplexer _redis;
    private readonly ISeqSeedSource _seedSource;
    private readonly ConcurrentDictionary<Guid, RedisKey> _seededKeys = new();

    public RedisSequencer(IConnectionMultiplexer redis, ISeqSeedSource seedSource)
    {
        _redis = redis;
        _seedSource = seedSource;
    }

    public async ValueTask<long> NextAsync(Guid conversationId, CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();

        if (!_seededKeys.TryGetValue(conversationId, out var key))
        {
            key = (RedisKey)$"seq:{conversationId:N}";
            if (!await db.KeyExistsAsync(key))
            {
                var durableMax = await _seedSource.GetDurableMaxSeqAsync(conversationId, ct);
                // SET NX ensures concurrent cold-start nodes cannot overwrite an already-seeded counter.
                await db.StringSetAsync(key, durableMax, when: When.NotExists);
            }

            _seededKeys.TryAdd(conversationId, key);
        }

        return await db.StringIncrementAsync(key);
    }
}
