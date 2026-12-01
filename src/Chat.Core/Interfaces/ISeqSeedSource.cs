namespace Chat.Core.Interfaces;

/// <summary>
/// Provides the durable MAX(seq) for a conversation so Redis sequencers can cold-start
/// without ever repeating or regressing sequence numbers.
/// </summary>
public interface ISeqSeedSource
{
    Task<long> GetDurableMaxSeqAsync(Guid conversationId, CancellationToken ct = default);
}
