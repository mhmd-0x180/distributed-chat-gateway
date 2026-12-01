using System.Collections.Concurrent;
using Chat.Core.Interfaces;

namespace Chat.Infrastructure.InMemory;

public sealed class InMemoryPresenceStore : IPresenceStore
{
    private readonly ConcurrentDictionary<Guid, string> _presence = new();

    public ValueTask SetOnlineAsync(Guid userId, string nodeId, CancellationToken ct = default)
    {
        _presence[userId] = nodeId;
        return ValueTask.CompletedTask;
    }

    public ValueTask SetOfflineAsync(Guid userId, string nodeId, CancellationToken ct = default)
    {
        // Only remove if this node still owns the presence entry, preventing a stale disconnect
        // from wiping a faster reconnect on another node.
        _presence.TryRemove(new KeyValuePair<Guid, string>(userId, nodeId));
        return ValueTask.CompletedTask;
    }

    public ValueTask<string?> GetNodeIdAsync(Guid userId, CancellationToken ct = default)
    {
        _presence.TryGetValue(userId, out var nodeId);
        return ValueTask.FromResult(nodeId);
    }

    public ValueTask RefreshBatchAsync(IReadOnlyCollection<Guid> userIds, string nodeId, CancellationToken ct = default)
    {
        foreach (var userId in userIds)
        {
            _presence[userId] = nodeId;
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask RemoveBatchAsync(IReadOnlyCollection<Guid> userIds, string nodeId, CancellationToken ct = default)
    {
        foreach (var userId in userIds)
        {
            _presence.TryRemove(new KeyValuePair<Guid, string>(userId, nodeId));
        }

        return ValueTask.CompletedTask;
    }
}
