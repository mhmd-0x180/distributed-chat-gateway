using Chat.Contracts;
using Chat.Core;
using Chat.Core.Interfaces;

namespace Chat.Infrastructure.InMemory;

public sealed class InMemoryMessageRouter : IMessageRouter
{
    private readonly IPresenceStore _presence;
    private readonly ILocalDelivery _localDelivery;
    private readonly NodeOptions _nodeOptions;

    public InMemoryMessageRouter(
        IPresenceStore presence,
        ILocalDelivery localDelivery,
        NodeOptions nodeOptions)
    {
        _presence = presence;
        _localDelivery = localDelivery;
        _nodeOptions = nodeOptions;
    }

    public async ValueTask RouteDirectAsync(Guid recipientUserId, ChatMessageDto message, CancellationToken ct = default)
    {
        var targetNode = await _presence.GetNodeIdAsync(recipientUserId, ct);

        // Offline recipient: skip live delivery; client replays by seq on reconnect.
        if (targetNode is null)
        {
            return;
        }

        if (string.Equals(targetNode, _nodeOptions.NodeId, StringComparison.Ordinal))
        {
            await _localDelivery.SendDirectToUserAsync(recipientUserId, message, ct);
        }
    }

    public async ValueTask RouteDeliveredAsync(Guid senderUserId, DeliveryReceiptDto receipt, CancellationToken ct = default)
    {
        var targetNode = await _presence.GetNodeIdAsync(senderUserId, ct);
        if (string.Equals(targetNode, _nodeOptions.NodeId, StringComparison.Ordinal))
        {
            await _localDelivery.SendDeliveredToUserAsync(senderUserId, receipt, ct);
        }
    }

    public ValueTask RouteChannelBatchAsync(Guid channelId, ChatMessageDto[] batch, CancellationToken ct = default)
    {
        return _localDelivery.SendBatchToChannelAsync(channelId, batch, ct);
    }
}