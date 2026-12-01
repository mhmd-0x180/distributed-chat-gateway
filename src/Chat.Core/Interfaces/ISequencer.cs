namespace Chat.Core.Interfaces;

/// <summary>
/// Generates strictly monotonic, per-conversation sequence numbers across all gateway nodes.
/// Ordering relies solely on seq, never wall-clock timestamps.
/// </summary>
public interface ISequencer
{
    ValueTask<long> NextAsync(Guid conversationId, CancellationToken ct = default);
}