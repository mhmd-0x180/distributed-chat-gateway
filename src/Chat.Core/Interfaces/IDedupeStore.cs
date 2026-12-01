namespace Chat.Core.Interfaces;

/// <summary>
/// Enforces idempotent sends per (conversationId, senderId, clientMsgId).
/// </summary>
public interface IDedupeStore
{
    ValueTask<long?> TryGetAsync(Guid conversationId, Guid senderId, Guid clientMsgId, CancellationToken ct = default);

    /// <summary>
    /// Atomically records the seq if absent. Returns (true, seq) if inserted,
    /// or (false, existingSeq) if a concurrent request already won.
    /// </summary>
    ValueTask<(bool Inserted, long Seq)> TryRegisterAsync(
        Guid conversationId,
        Guid senderId,
        Guid clientMsgId,
        long seq,
        CancellationToken ct = default);
}