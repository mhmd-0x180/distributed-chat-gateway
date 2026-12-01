using System.Collections.Concurrent;
using Chat.Contracts;
using Chat.Core.Interfaces;

namespace Chat.Infrastructure.InMemory;

public sealed class InMemoryMembershipStore : IMembershipStore
{
    public static readonly Guid AliceId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid BobId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid DemoDmConversationId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<Guid, MemberRole>> _members = new();
    private readonly ConcurrentDictionary<Guid, string> _conversationTypes = new();

    public InMemoryMembershipStore()
    {
        AddDirectConversation(DemoDmConversationId, AliceId, BobId);
    }

    public void AddDirectConversation(Guid conversationId, Guid userA, Guid userB)
    {
        _conversationTypes[conversationId] = ConversationTypes.Direct;
        var map = _members.GetOrAdd(conversationId, static _ => new ConcurrentDictionary<Guid, MemberRole>());
        map[userA] = MemberRole.Member;
        map[userB] = MemberRole.Member;
    }

    public void AddChannelMember(Guid channelId, Guid userId, MemberRole role)
    {
        _conversationTypes[channelId] = ConversationTypes.Channel;
        var map = _members.GetOrAdd(channelId, static _ => new ConcurrentDictionary<Guid, MemberRole>());
        map[userId] = role;
    }

    public ValueTask<MemberRole?> GetRoleAsync(Guid conversationId, Guid userId, CancellationToken ct = default)
    {
        if (_members.TryGetValue(conversationId, out var map) && map.TryGetValue(userId, out var role))
        {
            return ValueTask.FromResult<MemberRole?>(role);
        }

        return ValueTask.FromResult<MemberRole?>(null);
    }

    public ValueTask<string?> GetConversationTypeAsync(Guid conversationId, CancellationToken ct = default)
    {
        _conversationTypes.TryGetValue(conversationId, out var type);
        return ValueTask.FromResult(type);
    }

    public ValueTask<Guid?> GetDirectRecipientAsync(Guid conversationId, Guid senderId, CancellationToken ct = default)
    {
        if (!_conversationTypes.TryGetValue(conversationId, out var type) || type != ConversationTypes.Direct)
        {
            return ValueTask.FromResult<Guid?>(null);
        }

        if (!_members.TryGetValue(conversationId, out var map))
        {
            return ValueTask.FromResult<Guid?>(null);
        }

        foreach (var userId in map.Keys)
        {
            if (userId != senderId)
            {
                return ValueTask.FromResult<Guid?>(userId);
            }
        }

        return ValueTask.FromResult<Guid?>(null);
    }

    public ValueTask<IReadOnlyList<Guid>> GetUserChannelsAsync(Guid userId, CancellationToken ct = default)
    {
        var channels = new List<Guid>();
        foreach (var (conversationId, type) in _conversationTypes)
        {
            if (type == ConversationTypes.Channel &&
                _members.TryGetValue(conversationId, out var map) &&
                map.ContainsKey(userId))
            {
                channels.Add(conversationId);
            }
        }

        return ValueTask.FromResult<IReadOnlyList<Guid>>(channels);
    }
}
