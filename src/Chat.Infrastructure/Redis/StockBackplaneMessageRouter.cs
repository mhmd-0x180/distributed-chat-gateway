using Chat.Contracts;
using Chat.Core.Interfaces;

namespace Chat.Infrastructure.Redis;

/// <summary>
/// Benchmark baseline router used only when Routing:Mode = StockBackplane.
/// Delegates directly to SignalR IHubContext (ILocalDelivery), letting SignalR's built-in
/// StackExchangeRedis backplane broadcast every user/group invocation across all nodes.
/// </summary>
public sealed class StockBackplaneMessageRouter : IMessageRouter
{
    private readonly ILocalDelivery _delivery;

    public StockBackplaneMessageRouter(ILocalDelivery delivery)
    {
        _delivery = delivery;
    }

    public ValueTask RouteDirectAsync(Guid recipientUserId, ChatMessageDto message, CancellationToken ct = default)
    {
        return _delivery.SendDirectToUserAsync(recipientUserId, message, ct);
    }

    public ValueTask RouteDeliveredAsync(Guid senderUserId, DeliveryReceiptDto receipt, CancellationToken ct = default)
    {
        return _delivery.SendDeliveredToUserAsync(senderUserId, receipt, ct);
    }

    public ValueTask RouteChannelBatchAsync(Guid channelId, ChatMessageDto[] batch, CancellationToken ct = default)
    {
        if (batch.Length == 0)
        {
            return ValueTask.CompletedTask;
        }

        return _delivery.SendBatchToChannelAsync(channelId, batch, ct);
    }
}
