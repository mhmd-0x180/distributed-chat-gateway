using Chat.Contracts;
using Chat.Core;
using Chat.Core.Interfaces;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Primitives;

namespace Chat.Infrastructure.Persistence;

/// <summary>
/// Bounded per-node TTL cache over IMembershipStore.
/// Prevents per-message PostgreSQL lookups on the hot send path.
/// </summary>
public sealed class CachedMembershipStore : IMembershipStore, IMembershipCacheInvalidator, IDisposable
{
    private readonly IMembershipStore _inner;
    private readonly MemoryCache _cache;
    private readonly TimeSpan _ttl;
    private CancellationTokenSource _resetCts = new();

    private readonly record struct RoleKey(Guid ConversationId, Guid UserId);
    private readonly record struct ConvTypeKey(Guid ConversationId);
    private readonly record struct RecipientKey(Guid ConversationId, Guid SenderId);
    private readonly record struct ChannelsKey(Guid UserId);

    public CachedMembershipStore(IMembershipStore inner, MembershipCacheOptions options)
    {
        _inner = inner;
        _ttl = TimeSpan.FromSeconds(Math.Max(1, options.TtlSeconds));
        _cache = new MemoryCache(new MemoryCacheOptions
        {
            SizeLimit = Math.Max(1000, options.SizeLimit)
        });
    }

    public async ValueTask<MemberRole?> GetRoleAsync(Guid conversationId, Guid userId, CancellationToken ct = default)
    {
        var key = new RoleKey(conversationId, userId);
        if (_cache.TryGetValue(key, out MemberRole? cached))
        {
            return cached;
        }

        var role = await _inner.GetRoleAsync(conversationId, userId, ct);
        _cache.Set(key, role, CreateEntryOptions());
        return role;
    }

    public async ValueTask<string?> GetConversationTypeAsync(Guid conversationId, CancellationToken ct = default)
    {
        var key = new ConvTypeKey(conversationId);
        if (_cache.TryGetValue(key, out string? cached))
        {
            return cached;
        }

        var type = await _inner.GetConversationTypeAsync(conversationId, ct);
        _cache.Set(key, type, CreateEntryOptions());
        return type;
    }

    public async ValueTask<Guid?> GetDirectRecipientAsync(Guid conversationId, Guid senderId, CancellationToken ct = default)
    {
        var key = new RecipientKey(conversationId, senderId);
        if (_cache.TryGetValue(key, out Guid? cached))
        {
            return cached;
        }

        var recipient = await _inner.GetDirectRecipientAsync(conversationId, senderId, ct);
        _cache.Set(key, recipient, CreateEntryOptions());
        return recipient;
    }

    public async ValueTask<IReadOnlyList<Guid>> GetUserChannelsAsync(Guid userId, CancellationToken ct = default)
    {
        var key = new ChannelsKey(userId);
        if (_cache.TryGetValue(key, out IReadOnlyList<Guid>? cached) && cached is not null)
        {
            return cached;
        }

        var channels = await _inner.GetUserChannelsAsync(userId, ct);
        _cache.Set(key, channels, CreateEntryOptions());
        return channels;
    }

    public void InvalidateAll()
    {
        var oldCts = Interlocked.Exchange(ref _resetCts, new CancellationTokenSource());
        oldCts.Cancel();
        oldCts.Dispose();
    }

    private MemoryCacheEntryOptions CreateEntryOptions()
    {
        return new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = _ttl,
            Size = 1
        }.AddExpirationToken(new CancellationChangeToken(_resetCts.Token));
    }

    public void Dispose()
    {
        _resetCts.Dispose();
        _cache.Dispose();
    }
}
