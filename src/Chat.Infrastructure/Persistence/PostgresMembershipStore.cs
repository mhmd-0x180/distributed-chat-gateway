using Chat.Contracts;
using Chat.Core.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Chat.Infrastructure.Persistence;

/// <summary>
/// Reads conversation membership, roles, and types from PostgreSQL.
/// Always wrap with CachedMembershipStore so the message hot path never hits the DB.
/// </summary>
public sealed class PostgresMembershipStore : IMembershipStore
{
    private readonly IDbContextFactory<ChatDbContext> _dbFactory;

    public PostgresMembershipStore(IDbContextFactory<ChatDbContext> dbFactory)
    {
        _dbFactory = dbFactory;
    }

    public async ValueTask<MemberRole?> GetRoleAsync(Guid conversationId, Guid userId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var roleText = await db.Members
            .AsNoTracking()
            .Where(m => m.ConversationId == conversationId && m.UserId == userId)
            .Select(m => m.Role)
            .FirstOrDefaultAsync(ct);

        return ParseRole(roleText);
    }

    public async ValueTask<string?> GetConversationTypeAsync(Guid conversationId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        return await db.Conversations
            .AsNoTracking()
            .Where(c => c.Id == conversationId)
            .Select(c => c.Type)
            .FirstOrDefaultAsync(ct);
    }

    public async ValueTask<Guid?> GetDirectRecipientAsync(Guid conversationId, Guid senderId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var recipient = await (
            from c in db.Conversations.AsNoTracking()
            join m in db.Members.AsNoTracking() on c.Id equals m.ConversationId
            where c.Id == conversationId && c.Type == ConversationTypes.Direct && m.UserId != senderId
            select (Guid?)m.UserId
        ).FirstOrDefaultAsync(ct);

        return recipient;
    }

    public async ValueTask<IReadOnlyList<Guid>> GetUserChannelsAsync(Guid userId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var channels = await (
            from m in db.Members.AsNoTracking()
            join c in db.Conversations.AsNoTracking() on m.ConversationId equals c.Id
            where m.UserId == userId && c.Type == ConversationTypes.Channel
            select c.Id
        ).ToListAsync(ct);

        return channels;
    }

    private static MemberRole? ParseRole(string? roleText) => roleText switch
    {
        "member" => MemberRole.Member,
        "poster" => MemberRole.Poster,
        "listener" => MemberRole.Listener,
        _ => null
    };
}
