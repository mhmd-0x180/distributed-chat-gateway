using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Chat.Core.Interfaces;

namespace Chat.Infrastructure.InMemory;

public sealed class InMemorySequencer : ISequencer
{
    // StrongBox<long> allows lock-free Interlocked.Increment per conversation without allocating on increments.
    private readonly ConcurrentDictionary<Guid, StrongBox<long>> _counters = new();

    public ValueTask<long> NextAsync(Guid conversationId, CancellationToken ct = default)
    {
        var box = _counters.GetOrAdd(conversationId, static _ => new StrongBox<long>(0));
        var next = Interlocked.Increment(ref box.Value);
        return ValueTask.FromResult(next);
    }
}