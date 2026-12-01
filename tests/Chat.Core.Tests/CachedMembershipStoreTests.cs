using Chat.Contracts;
using Chat.Core;
using Chat.Core.Interfaces;
using Chat.Infrastructure.Persistence;
using Xunit;

namespace Chat.Core.Tests;

public sealed class CachedMembershipStoreTests
{
    private sealed class CountingMembershipStore : IMembershipStore
    {
        public int RoleCalls { get; private set; }
        public int TypeCalls { get; private set; }
        public int RecipientCalls { get; private set; }
        public int ChannelCalls { get; private set; }

        public ValueTask<MemberRole?> GetRoleAsync(Guid conversationId, Guid userId, CancellationToken ct = default)
        {
            RoleCalls++;
            return ValueTask.FromResult<MemberRole?>(MemberRole.Poster);
        }

        public ValueTask<string?> GetConversationTypeAsync(Guid conversationId, CancellationToken ct = default)
        {
            TypeCalls++;
            return ValueTask.FromResult<string?>(ConversationTypes.Channel);
        }

        public ValueTask<Guid?> GetDirectRecipientAsync(Guid conversationId, Guid senderId, CancellationToken ct = default)
        {
            RecipientCalls++;
            return ValueTask.FromResult<Guid?>(Guid.Empty);
        }

        public ValueTask<IReadOnlyList<Guid>> GetUserChannelsAsync(Guid userId, CancellationToken ct = default)
        {
            ChannelCalls++;
            return ValueTask.FromResult<IReadOnlyList<Guid>>(Array.Empty<Guid>());
        }
    }

    [Fact]
    public async Task GetRole_CachesResult_AndAvoidsRepeatedLookups()
    {
        var inner = new CountingMembershipStore();
        using var cached = new CachedMembershipStore(inner, new MembershipCacheOptions { TtlSeconds = 30, SizeLimit = 1000 });

        var convId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        var first = await cached.GetRoleAsync(convId, userId);
        var second = await cached.GetRoleAsync(convId, userId);

        Assert.Equal(MemberRole.Poster, first);
        Assert.Equal(MemberRole.Poster, second);
        Assert.Equal(1, inner.RoleCalls);
    }

    [Fact]
    public async Task InvalidateAll_ForcesFreshLookup()
    {
        var inner = new CountingMembershipStore();
        using var cached = new CachedMembershipStore(inner, new MembershipCacheOptions { TtlSeconds = 60, SizeLimit = 1000 });

        var convId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        await cached.GetRoleAsync(convId, userId);
        cached.InvalidateAll();
        await cached.GetRoleAsync(convId, userId);

        Assert.Equal(2, inner.RoleCalls);
    }
}
