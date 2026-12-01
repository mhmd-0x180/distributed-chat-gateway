namespace Chat.Core.Interfaces;

/// <summary>
/// Tracks which gateway node currently holds a user's active WebSocket connection.
/// </summary>
public interface IPresenceStore
{
    ValueTask SetOnlineAsync(Guid userId, string nodeId, CancellationToken ct = default);
    ValueTask SetOfflineAsync(Guid userId, string nodeId, CancellationToken ct = default);
    ValueTask<string?> GetNodeIdAsync(Guid userId, CancellationToken ct = default);
    ValueTask RefreshBatchAsync(IReadOnlyCollection<Guid> userIds, string nodeId, CancellationToken ct = default);
    ValueTask RemoveBatchAsync(IReadOnlyCollection<Guid> userIds, string nodeId, CancellationToken ct = default);
}
