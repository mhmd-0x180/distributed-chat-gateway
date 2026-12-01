using System.Collections.Concurrent;
using System.Diagnostics;
using Chat.Contracts;
using Chat.Core;
using Chat.Core.Interfaces;
using Chat.Core.Services;
using MessagePack;
using StackExchange.Redis;

namespace Chat.Infrastructure.Redis;

/// <summary>
/// Custom targeted router with cached RedisChannel instances to avoid per-message string/UTF-8 allocations:
/// - Same-node DM: delivers locally via ILocalDelivery and skips Redis pub/sub entirely.
/// - Cross-node DM: publishes a MessagePack envelope ONLY to node:{targetNodeId}.
/// - Channel batch: publishes ONE MessagePack batch to channel:{channelId} for all nodes to fan out locally.
/// </summary>
public sealed class RedisMessageRouter : IMessageRouter
{
    private readonly IConnectionMultiplexer _redis;
    private readonly IPresenceStore _presence;
    private readonly ILocalDelivery _localDelivery;
    private readonly NodeOptions _nodeOptions;
    private readonly ChatMetrics? _metrics;

    private readonly ConcurrentDictionary<string, RedisChannel> _nodeChannels = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, RedisChannel> _broadcastChannels = new();

    public RedisMessageRouter(
        IConnectionMultiplexer redis,
        IPresenceStore presence,
        ILocalDelivery localDelivery,
        NodeOptions nodeOptions,
        ChatMetrics? metrics = null)
    {
        _redis = redis;
        _presence = presence;
        _localDelivery = localDelivery;
        _nodeOptions = nodeOptions;
        _metrics = metrics;
    }

    public async ValueTask RouteDirectAsync(Guid recipientUserId, ChatMessageDto message, CancellationToken ct = default)
    {
        var targetNode = await _presence.GetNodeIdAsync(recipientUserId, ct);
        if (targetNode is null)
        {
            return;
        }

        if (string.Equals(targetNode, _nodeOptions.NodeId, StringComparison.Ordinal))
        {
            await _localDelivery.SendDirectToUserAsync(recipientUserId, message, ct);
            return;
        }

        var envelope = new NodeRouteEnvelope
        {
            Kind = NodeRouteKind.DirectMessage,
            TargetUserId = recipientUserId,
            Message = message
        };

        var channel = _nodeChannels.GetOrAdd(targetNode, static n => RedisChannel.Literal($"node:{n}"));
        await PublishMeasuredAsync(channel, MessagePackSerializer.Serialize(envelope));
    }

    public async ValueTask RouteDeliveredAsync(Guid senderUserId, DeliveryReceiptDto receipt, CancellationToken ct = default)
    {
        var targetNode = await _presence.GetNodeIdAsync(senderUserId, ct);
        if (targetNode is null)
        {
            return;
        }

        if (string.Equals(targetNode, _nodeOptions.NodeId, StringComparison.Ordinal))
        {
            await _localDelivery.SendDeliveredToUserAsync(senderUserId, receipt, ct);
            return;
        }

        var envelope = new NodeRouteEnvelope
        {
            Kind = NodeRouteKind.DeliveryReceipt,
            TargetUserId = senderUserId,
            Receipt = receipt
        };

        var channel = _nodeChannels.GetOrAdd(targetNode, static n => RedisChannel.Literal($"node:{n}"));
        await PublishMeasuredAsync(channel, MessagePackSerializer.Serialize(envelope));
    }

    public async ValueTask RouteChannelBatchAsync(Guid channelId, ChatMessageDto[] batch, CancellationToken ct = default)
    {
        if (batch.Length == 0)
        {
            return;
        }

        var envelope = new ChannelBatchEnvelope
        {
            ChannelId = channelId,
            Batch = batch
        };

        var channel = _broadcastChannels.GetOrAdd(channelId, static id => RedisChannel.Literal($"channel:{id:N}"));
        await PublishMeasuredAsync(channel, MessagePackSerializer.Serialize(envelope));
    }

    private async Task PublishMeasuredAsync(RedisChannel channel, byte[] payload)
    {
        var startTs = Stopwatch.GetTimestamp();
        var sub = _redis.GetSubscriber();
        await sub.PublishAsync(channel, payload, CommandFlags.FireAndForget);
        _metrics?.RecordRedisPublishDurationMs(Stopwatch.GetElapsedTime(startTs).TotalMilliseconds);
    }
}
