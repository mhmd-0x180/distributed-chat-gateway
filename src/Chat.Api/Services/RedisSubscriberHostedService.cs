using Chat.Core;
using Chat.Core.Interfaces;
using Chat.Infrastructure.Redis;
using MessagePack;
using StackExchange.Redis;

namespace Chat.Api.Services;

/// <summary>
/// Subscribes to this node's targeted DM channel (node:{nodeId}) and all broadcast channels (channel:*).
/// Deserializes directly from ReadOnlyMemory<byte> to avoid an intermediate byte[] copy per message.
/// </summary>
public sealed class RedisSubscriberHostedService : BackgroundService
{
    private readonly IConnectionMultiplexer _redis;
    private readonly ILocalDelivery _localDelivery;
    private readonly NodeOptions _nodeOptions;
    private readonly ILogger<RedisSubscriberHostedService> _logger;

    public RedisSubscriberHostedService(
        IConnectionMultiplexer redis,
        ILocalDelivery localDelivery,
        NodeOptions nodeOptions,
        ILogger<RedisSubscriberHostedService> logger)
    {
        _redis = redis;
        _localDelivery = localDelivery;
        _nodeOptions = nodeOptions;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var subscriber = _redis.GetSubscriber();
        var nodeChannel = RedisChannel.Literal($"node:{_nodeOptions.NodeId}");
        var broadcastPattern = RedisChannel.Pattern("channel:*");

        var nodeQueue = await subscriber.SubscribeAsync(nodeChannel);
        var channelQueue = await subscriber.SubscribeAsync(broadcastPattern);

        _logger.LogInformation("[{NodeId}] Subscribed to Redis channels '{NodeChannel}' and 'channel:*'.",
            _nodeOptions.NodeId, nodeChannel);

        nodeQueue.OnMessage(msg =>
        {
            try
            {
                if (msg.Message.IsNullOrEmpty) return;
                ReadOnlyMemory<byte> memory = msg.Message;
                if (memory.IsEmpty) return;

                var envelope = MessagePackSerializer.Deserialize<NodeRouteEnvelope>(memory);
                _ = DispatchNodeEnvelopeAsync(envelope);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[{NodeId}] Error handling node pub/sub message.", _nodeOptions.NodeId);
            }
        });

        channelQueue.OnMessage(async msg =>
        {
            try
            {
                if (msg.Message.IsNullOrEmpty) return;
                ReadOnlyMemory<byte> memory = msg.Message;
                if (memory.IsEmpty) return;

                var envelope = MessagePackSerializer.Deserialize<ChannelBatchEnvelope>(memory);
                if (envelope.Batch.Length > 0)
                {
                    await _localDelivery.SendBatchToChannelAsync(envelope.ChannelId, envelope.Batch);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[{NodeId}] Error handling channel pub/sub batch.", _nodeOptions.NodeId);
            }
        });

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        finally
        {
            await nodeQueue.UnsubscribeAsync();
            await channelQueue.UnsubscribeAsync();
        }
    }

    private async Task DispatchNodeEnvelopeAsync(NodeRouteEnvelope envelope)
    {
        try
        {
            if (envelope.Kind == NodeRouteKind.DirectMessage && envelope.Message is not null)
            {
                await _localDelivery.SendDirectToUserAsync(envelope.TargetUserId, envelope.Message);
            }
            else if (envelope.Kind == NodeRouteKind.DeliveryReceipt && envelope.Receipt is not null)
            {
                await _localDelivery.SendDeliveredToUserAsync(envelope.TargetUserId, envelope.Receipt);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[{NodeId}] Error dispatching node pub/sub message.", _nodeOptions.NodeId);
        }
    }
}
