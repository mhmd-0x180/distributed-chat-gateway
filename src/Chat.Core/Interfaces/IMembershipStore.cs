using Chat.Contracts;

namespace Chat.Core.Interfaces;

/// <summary>
/// Resolves conversation membership, roles, and types. Implementations cache in memory to keep DB reads off the hot path.
/// </summary>
public interface IMembershipStore
{
    ValueTask<MemberRole?> GetRoleAsync(Guid conversationId, Guid userId, CancellationToken ct = default);
    ValueTask<string?> GetConversationTypeAsync(Guid conversationId, CancellationToken ct = default);
    ValueTask<Guid?> GetDirectRecipientAsync(Guid conversationId, Guid senderId, CancellationToken ct = default);
    ValueTask<IReadOnlyList<Guid>> GetUserChannelsAsync(Guid userId, CancellationToken ct = default);
}
