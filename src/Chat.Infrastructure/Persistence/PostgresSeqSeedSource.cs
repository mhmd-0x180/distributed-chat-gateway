using Chat.Core.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Chat.Infrastructure.Persistence;

/// <summary>
/// Queries PostgreSQL MAX(seq) using the (conversation_id, seq) primary key index (index-only scan).
/// </summary>
public sealed class PostgresSeqSeedSource : ISeqSeedSource
{
    private readonly IDbContextFactory<ChatDbContext> _dbFactory;

    public PostgresSeqSeedSource(IDbContextFactory<ChatDbContext> dbFactory)
    {
        _dbFactory = dbFactory;
    }

    public async Task<long> GetDurableMaxSeqAsync(Guid conversationId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var maxSeq = await db.Messages
            .AsNoTracking()
            .Where(m => m.ConversationId == conversationId)
            .Select(m => (long?)m.Seq)
            .MaxAsync(ct);

        return maxSeq ?? 0L;
    }
}
