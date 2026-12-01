using Chat.Contracts;

namespace Chat.Core.Interfaces;

/// <summary>
/// Routes messages and receipts either locally (same node) or across nodes (Redis pub/sub in Phase 5).
/// </summary>
public interface IMessageRouter
{
    ValueTask RouteDirectAsync(Guid recipientUserId, ChatMessageDto message, CancellationToken ct = default);
    ValueTask RouteDeliveredAsync(Guid senderUserId, DeliveryReceiptDto receipt, CancellationToken ct = default);
    ValueTask RouteChannelBatchAsync(Guid channelId, ChatMessageDto[] batch, CancellationToken ct = default);
}