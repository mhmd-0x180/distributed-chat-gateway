using MessagePack;

namespace Chat.Contracts;

// Integer keys encode DTOs as compact MessagePack arrays rather than string-keyed maps,
// reducing per-message payload size and serialization CPU on the hot path.

[MessagePackObject]
public sealed class AckDto
{
    [Key(0)]
    public long Seq { get; init; }
}

[MessagePackObject]
public sealed class ChatMessageDto
{
    [Key(0)]
    public Guid ConversationId { get; init; }

    [Key(1)]
    public long Seq { get; init; }

    [Key(2)]
    public Guid SenderId { get; init; }

    [Key(3)]
    public Guid ClientMsgId { get; init; }

    [Key(4)]
    public string Body { get; init; } = string.Empty;

    [Key(5)]
    public long SentAtUtcTicks { get; init; }
}

[MessagePackObject]
public sealed class DeliveryReceiptDto
{
    [Key(0)]
    public Guid ConversationId { get; init; }

    [Key(1)]
    public long Seq { get; init; }
}