using System.Collections.Concurrent;
using Chat.Contracts;
using Chat.Core.Interfaces;

namespace Chat.Infrastructure.InMemory;

public sealed class InMemoryMessageStore : IMessageStore, IPersistMetrics
{
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<long, ChatMessageDto>> _store = new();
    private long _totalPersisted;

    public long QueueDepth => 0;
    public double LastWriteLagMs => 0;
    public long TotalPersisted => Volatile.Read(ref _totalPersisted);
    public long TotalFlushErrors => 0;

    public ValueTask EnqueuePersistAsync(ChatMessageDto message, CancellationToken ct = default)
    {
        var conversation = _store.GetOrAdd(message.ConversationId, static _ => new ConcurrentDictionary<long, ChatMessageDto>());
        if (conversation.TryAdd(message.Seq, message))
        {
            Interlocked.Increment(ref _totalPersisted);
        }

        return ValueTask.CompletedTask;
    }

    public Task<IReadOnlyList<ChatMessageDto>> GetAfterSeqAsync(
        Guid conversationId,
        long afterSeq,
        int limit,
        bool capToLatest = false,
        CancellationToken ct = default)
    {
        if (!_store.TryGetValue(conversationId, out var conversation))
        {
            return Task.FromResult<IReadOnlyList<ChatMessageDto>>(Array.Empty<ChatMessageDto>());
        }

        var clampedLimit = Math.Clamp(limit, 1, 100);
        var result = new List<ChatMessageDto>(conversation.Count);

        foreach (var kvp in conversation)
        {
            if (kvp.Key > afterSeq)
            {
                result.Add(kvp.Value);
            }
        }

        // Order strictly by seq, never timestamps.
        result.Sort(static (a, b) => a.Seq.CompareTo(b.Seq));

        if (result.Count > clampedLimit)
        {
            if (capToLatest)
            {
                result.RemoveRange(0, result.Count - clampedLimit);
            }
            else
            {
                result.RemoveRange(clampedLimit, result.Count - clampedLimit);
            }
        }

        return Task.FromResult<IReadOnlyList<ChatMessageDto>>(result);
    }

    public Task<long> GetMaxSeqAsync(Guid conversationId, CancellationToken ct = default)
    {
        if (!_store.TryGetValue(conversationId, out var conversation) || conversation.IsEmpty)
        {
            return Task.FromResult(0L);
        }

        long max = 0;
        foreach (var seq in conversation.Keys)
        {
            if (seq > max)
            {
                max = seq;
            }
        }

        return Task.FromResult(max);
    }
}
