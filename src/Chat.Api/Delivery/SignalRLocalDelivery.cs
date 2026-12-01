using System.Collections.Concurrent;
using Chat.Api.Hubs;
using Chat.Contracts;
using Chat.Core.Interfaces;
using Chat.Core.Services;
using Microsoft.AspNetCore.SignalR;

namespace Chat.Api.Delivery;

public sealed class SignalRLocalDelivery : ILocalDelivery
{
    private readonly IHubContext<ChatHub> _hubContext;
    private readonly ChatMetrics _metrics;

    // Channel group names are few and long-lived; caching avoids Guid.ToString() on every broadcast flush.
    private readonly ConcurrentDictionary<Guid, string> _channelGroupNames = new();

    public SignalRLocalDelivery(IHubContext<ChatHub> hubContext, ChatMetrics metrics)
    {
        _hubContext = hubContext;
        _metrics = metrics;
    }

    public ValueTask SendDirectToUserAsync(Guid userId, ChatMessageDto message, CancellationToken ct = default)
    {
        _metrics.RecordMessageOut("dm");
        return new ValueTask(_hubContext.Clients.User(userId.ToString()).SendAsync(HubEvents.Message, message, ct));
    }

    public ValueTask SendDeliveredToUserAsync(Guid userId, DeliveryReceiptDto receipt, CancellationToken ct = default)
    {
        return new ValueTask(_hubContext.Clients.User(userId.ToString()).SendAsync(HubEvents.Delivered, receipt, ct));
    }

    public ValueTask SendBatchToChannelAsync(Guid channelId, ChatMessageDto[] batch, CancellationToken ct = default)
    {
        _metrics.RecordMessageOut("channel", batch.Length);
        var groupName = _channelGroupNames.GetOrAdd(channelId, static id => id.ToString());
        return new ValueTask(_hubContext.Clients.Group(groupName).SendAsync(HubEvents.Messages, batch, ct));
    }
}
