using System.Diagnostics;
using Chat.Contracts;
using Chat.Core.Interfaces;

namespace Chat.Infrastructure.InMemory;

/// <summary>
/// In-memory counterpart to PostgresSeeder so /dev/seed works when running single-node without PostgreSQL.
/// </summary>
public sealed class InMemorySeeder : IChatSeeder
{
    private readonly InMemoryUserStore _users;
    private readonly InMemoryMembershipStore _membership;
    private readonly IMembershipCacheInvalidator _cacheInvalidator;

    public InMemorySeeder(
        InMemoryUserStore users,
        InMemoryMembershipStore membership,
        IMembershipCacheInvalidator cacheInvalidator)
    {
        _users = users;
        _membership = membership;
        _cacheInvalidator = cacheInvalidator;
    }

    public async Task<SeedResponse> SeedAsync(SeedRequest request, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var userCount = Math.Max(request.Users, Math.Max(request.DmPairs * 2, request.ChannelListeners + request.ChannelPosters));
        var dmPairsCount = Math.Max(0, request.DmPairs);
        var posterCount = Math.Max(0, request.ChannelPosters);
        var listenerCount = Math.Max(0, request.ChannelListeners);
        var runTag = Guid.NewGuid().ToString("N")[..8];

        var userIds = new Guid[userCount];
        for (var i = 0; i < userCount; i++)
        {
            var id = Guid.NewGuid();
            await _users.EnsureUserAsync(id, $"u_{runTag}_{i}", ct);
            userIds[i] = id;
        }

        var dmPairs = new List<SeedDmPairDto>(dmPairsCount);
        for (var i = 0; i < dmPairsCount; i++)
        {
            var convId = Guid.NewGuid();
            var userA = userIds[i * 2];
            var userB = userIds[i * 2 + 1];
            _membership.AddDirectConversation(convId, userA, userB);
            dmPairs.Add(new SeedDmPairDto { ConversationId = convId, UserAId = userA, UserBId = userB });
        }

        var channelId = Guid.NewGuid();
        var posterIds = new List<Guid>(posterCount);
        for (var i = 0; i < posterCount; i++)
        {
            var posterId = userIds[i];
            _membership.AddChannelMember(channelId, posterId, MemberRole.Poster);
            posterIds.Add(posterId);
        }

        var listenerIds = new List<Guid>(listenerCount);
        for (var i = 0; i < listenerCount; i++)
        {
            var listenerId = userIds[posterCount + i];
            _membership.AddChannelMember(channelId, listenerId, MemberRole.Listener);
            listenerIds.Add(listenerId);
        }

        _cacheInvalidator.InvalidateAll();
        sw.Stop();

        return new SeedResponse
        {
            ChannelId = channelId,
            PosterIds = posterIds,
            ListenerIds = listenerIds,
            DmPairs = dmPairs,
            ElapsedMs = sw.ElapsedMilliseconds
        };
    }
}
