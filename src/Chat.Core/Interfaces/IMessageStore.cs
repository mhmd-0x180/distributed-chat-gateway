using Chat.Contracts;

namespace Chat.Core.Interfaces;

/// <summary>
/// Persistence and replay boundary. On the hot path, EnqueuePersistAsync must never block on DB I/O.
/// </summary>
public interface IMessageStore
{
    ValueTask EnqueuePersistAsync(ChatMessageDto message, CancellationToken ct = default);

    /// <summary>
    /// Returns messages with seq > afterSeq ordered ascending by seq.
    /// When capToLatest is true (channels), caps results to the most recent <paramref name="limit"/> messages.
    /// </summary>
    Task<IReadOnlyList<ChatMessageDto>> GetAfterSeqAsync(
        Guid conversationId,
        long afterSeq,
        int limit,
        bool capToLatest = false,
        CancellationToken ct = default);

    Task<long> GetMaxSeqAsync(Guid conversationId, CancellationToken ct = default);
}
