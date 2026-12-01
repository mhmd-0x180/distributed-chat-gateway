using Chat.Core.Interfaces;

namespace Chat.Infrastructure.InMemory;

public sealed class InMemorySeqSeedSource : ISeqSeedSource
{
    private readonly IMessageStore _messageStore;

    public InMemorySeqSeedSource(IMessageStore messageStore)
    {
        _messageStore = messageStore;
    }

    public Task<long> GetDurableMaxSeqAsync(Guid conversationId, CancellationToken ct = default)
    {
        return _messageStore.GetMaxSeqAsync(conversationId, ct);
    }
}
