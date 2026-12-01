using System.Collections.Concurrent;
using Chat.Core.Interfaces;

namespace Chat.Infrastructure.InMemory;

public sealed class InMemoryDedupeStore : IDedupeStore
{
    private readonly ConcurrentDictionary<(Guid ConversationId, Guid SenderId, Guid ClientMsgId), long> _entries = new();

    public ValueTask<long?> TryGetAsync(
        Guid conversationId,
        Guid senderId,
        Guid clientMsgId,
        CancellationToken ct = default)
    {
        if (_entries.TryGetValue((conversationId, senderId, clientMsgId), out var seq))
        {
            return ValueTask.FromResult<long?>(seq);
        }

        return ValueTask.FromResult<long?>(null);
    }

    public ValueTask<(bool Inserted, long Seq)> TryRegisterAsync(
        Guid conversationId,
        Guid senderId,
        Guid clientMsgId,
        long seq,
        CancellationToken ct = default)
    {
        var key = (conversationId, senderId, clientMsgId);
        if (_entries.TryAdd(key, seq))
        {
            return ValueTask.FromResult((true, seq));
        }

        var existing = _entries[key];
        return ValueTask.FromResult((false, existing));
    }
}