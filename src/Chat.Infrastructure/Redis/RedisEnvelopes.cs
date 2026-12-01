using Chat.Contracts;
using MessagePack;

namespace Chat.Infrastructure.Redis;

public enum NodeRouteKind : byte
{
    DirectMessage = 1,
    DeliveryReceipt = 2
}

/// <summary>
/// Compact MessagePack envelope published to node:{nodeId} for cross-node DMs and delivery receipts.
/// </summary>
[MessagePackObject]
public sealed class NodeRouteEnvelope
{
    [Key(0)]
    public NodeRouteKind Kind { get; init; }

    [Key(1)]
    public Guid TargetUserId { get; init; }

    [Key(2)]
    public ChatMessageDto? Message { get; init; }

    [Key(3)]
    public DeliveryReceiptDto? Receipt { get; init; }
}

/// <summary>
/// Compact MessagePack envelope published to channel:{channelId} once per ChannelBatcher flush.
/// </summary>
[MessagePackObject]
public sealed class ChannelBatchEnvelope
{
    [Key(0)]
    public Guid ChannelId { get; init; }

    [Key(1)]
    public ChatMessageDto[] Batch { get; init; } = Array.Empty<ChatMessageDto>();
}
