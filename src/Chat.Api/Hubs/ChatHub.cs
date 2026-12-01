using Chat.Api.Services;
using Chat.Contracts;
using Chat.Core;
using Chat.Core.Interfaces;
using Chat.Core.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace Chat.Api.Hubs;

/// <summary>
/// Thin gateway hub: extracts authenticated JWT identity, delegates validation and routing to Core services.
/// </summary>
[Authorize]
public sealed class ChatHub : Hub
{
    private readonly SendPipeline _sendPipeline;
    private readonly IPresenceStore _presence;
    private readonly IMembershipStore _membership;
    private readonly IMessageStore _messageStore;
    private readonly LocalConnectionTracker _connections;
    private readonly GracefulShutdownHostedService _shutdown;
    private readonly ChatMetrics _metrics;
    private readonly NodeOptions _nodeOptions;
    private readonly ILogger<ChatHub> _logger;

    public ChatHub(
        SendPipeline sendPipeline,
        IPresenceStore presence,
        IMembershipStore membership,
        IMessageStore messageStore,
        LocalConnectionTracker connections,
        GracefulShutdownHostedService shutdown,
        ChatMetrics metrics,
        NodeOptions nodeOptions,
        ILogger<ChatHub> logger)
    {
        _sendPipeline = sendPipeline;
        _presence = presence;
        _membership = membership;
        _messageStore = messageStore;
        _connections = connections;
        _shutdown = shutdown;
        _metrics = metrics;
        _nodeOptions = nodeOptions;
        _logger = logger;
    }

    public override async Task OnConnectedAsync()
    {
        if (_shutdown.IsShuttingDown || !TryGetUserId(out var userId))
        {
            Context.Abort();
            return;
        }

        _connections.OnConnected(userId);

        try
        {
            await _presence.SetOnlineAsync(userId, _nodeOptions.NodeId, Context.ConnectionAborted);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[{NodeId}] Failed to set presence online for {UserId}.", _nodeOptions.NodeId, userId);
        }

        var channels = await _membership.GetUserChannelsAsync(userId, Context.ConnectionAborted);
        foreach (var channelId in channels)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, channelId.ToString(), Context.ConnectionAborted);
        }

        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (exception is not null)
        {
            _metrics.RecordSlowClientDisconnect();
        }

        if (TryGetUserId(out var userId))
        {
            var lastConnectionClosed = _connections.OnDisconnected(userId);
            if (lastConnectionClosed && !_shutdown.IsShuttingDown)
            {
                try
                {
                    await _presence.SetOfflineAsync(userId, _nodeOptions.NodeId);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[{NodeId}] Failed to remove presence for {UserId}.", _nodeOptions.NodeId, userId);
                }
            }
        }

        await base.OnDisconnectedAsync(exception);
    }

    public async Task<AckDto> SendDirect(Guid conversationId, Guid clientMsgId, string body)
    {
        var senderId = RequireUserId();
        try
        {
            return await _sendPipeline.SendDirectAsync(
                conversationId,
                senderId,
                clientMsgId,
                body,
                Context.ConnectionAborted);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or ArgumentException or RateLimitExceededException or BackpressureException)
        {
            throw new HubException(ex.Message);
        }
    }

    public async Task<AckDto> SendToChannel(Guid channelId, Guid clientMsgId, string body)
    {
        var senderId = RequireUserId();
        try
        {
            return await _sendPipeline.SendToChannelAsync(
                channelId,
                senderId,
                clientMsgId,
                body,
                Context.ConnectionAborted);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or ArgumentException or RateLimitExceededException or BackpressureException)
        {
            throw new HubException(ex.Message);
        }
    }

    public async Task JoinChannel(Guid channelId)
    {
        var userId = RequireUserId();
        var role = await _membership.GetRoleAsync(channelId, userId, Context.ConnectionAborted);
        if (role is not (MemberRole.Listener or MemberRole.Poster))
        {
            throw new HubException("Membership is required to join this channel.");
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, channelId.ToString(), Context.ConnectionAborted);
    }

    public async Task<IReadOnlyList<ChatMessageDto>> Resync(Guid conversationId, long lastSeq)
    {
        var userId = RequireUserId();
        var role = await _membership.GetRoleAsync(conversationId, userId, Context.ConnectionAborted);
        if (role is null)
        {
            throw new HubException("User is not a member of this conversation.");
        }

        var convType = await _membership.GetConversationTypeAsync(conversationId, Context.ConnectionAborted);
        var capToLatest = string.Equals(convType, ConversationTypes.Channel, StringComparison.Ordinal);

        return await _messageStore.GetAfterSeqAsync(conversationId, lastSeq, 100, capToLatest, Context.ConnectionAborted);
    }

    public async Task DeliveryAck(Guid conversationId, long seq)
    {
        var userId = RequireUserId();
        await _sendPipeline.HandleDeliveryAckAsync(conversationId, userId, seq, Context.ConnectionAborted);
    }

    private bool TryGetUserId(out Guid userId)
    {
        return Guid.TryParse(Context.UserIdentifier, out userId);
    }

    private Guid RequireUserId()
    {
        if (!TryGetUserId(out var userId))
        {
            throw new HubException("Missing or invalid user identity.");
        }

        return userId;
    }
}
