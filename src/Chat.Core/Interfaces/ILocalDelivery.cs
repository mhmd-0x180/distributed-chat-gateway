using Chat.Contracts;

namespace Chat.Core.Interfaces;

/// <summary>
/// Adapter implemented by Chat.Api (SignalR) so Core and Infrastructure never depend on ASP.NET Core.
/// </summary>
public interface ILocalDelivery
{
    ValueTask SendDirectToUserAsync(Guid userId, ChatMessageDto message, CancellationToken ct = default);
    ValueTask SendDeliveredToUserAsync(Guid userId, DeliveryReceiptDto receipt, CancellationToken ct = default);
    ValueTask SendBatchToChannelAsync(Guid channelId, ChatMessageDto[] batch, CancellationToken ct = default);
}