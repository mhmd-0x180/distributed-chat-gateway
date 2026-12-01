using System.Diagnostics.Metrics;

namespace Chat.Core.Services;

/// <summary>
/// Central OpenTelemetry-compatible Meter using BCL System.Diagnostics.Metrics (no external SDK dependency in Core).
/// </summary>
public sealed class ChatMetrics : IDisposable
{
    public const string MeterName = "Chat.Gateway";

    private readonly Meter _meter;
    private readonly Counter<long> _messagesIn;
    private readonly Counter<long> _messagesOut;
    private readonly Counter<long> _slowClientDisconnects;
    private readonly Histogram<int> _channelBatchSize;
    private readonly Histogram<double> _batcherFlushDurationMs;
    private readonly Histogram<double> _redisPublishDurationMs;

    private Func<long>? _activeConnectionsProvider;
    private Func<long>? _persistQueueDepthProvider;
    private Func<double>? _persistWriteLagMsProvider;

    public ChatMetrics(string nodeId = "node-1")
    {
        _meter = new Meter(MeterName, "1.0.0");

        _messagesIn = _meter.CreateCounter<long>(
            "chat.messages.in",
            unit: "{message}",
            description: "Inbound messages accepted by SendPipeline.");

        _messagesOut = _meter.CreateCounter<long>(
            "chat.messages.out",
            unit: "{delivery}",
            description: "Outbound deliveries pushed to local SignalR connections/groups.");

        _slowClientDisconnects = _meter.CreateCounter<long>(
            "chat.clients.slow_disconnected",
            unit: "{connection}",
            description: "Client connections terminated with transport/send errors or timeouts.");

        _channelBatchSize = _meter.CreateHistogram<int>(
            "chat.channel.batch_size",
            unit: "{message}",
            description: "Number of messages per ChannelBatcher flush.");

        _batcherFlushDurationMs = _meter.CreateHistogram<double>(
            "chat.channel.flush_duration_ms",
            unit: "ms",
            description: "Duration of ChannelBatcher.FlushOnceAsync.");

        _redisPublishDurationMs = _meter.CreateHistogram<double>(
            "chat.redis.publish_duration_ms",
            unit: "ms",
            description: "Redis pub/sub publish latency.");

        var nodeTag = new KeyValuePair<string, object?>("node_id", nodeId);

        _meter.CreateObservableGauge(
            "chat.connections.active",
            () => new Measurement<long>(_activeConnectionsProvider?.Invoke() ?? 0, nodeTag),
            unit: "{connection}",
            description: "Active WebSocket connections on this gateway node.");

        _meter.CreateObservableGauge(
            "chat.persist.queue_depth",
            () => new Measurement<long>(_persistQueueDepthProvider?.Invoke() ?? 0, nodeTag),
            unit: "{message}",
            description: "Messages currently queued for PostgreSQL batch persistence.");

        _meter.CreateObservableGauge(
            "chat.persist.write_lag_ms",
            () => new Measurement<double>(_persistWriteLagMsProvider?.Invoke() ?? 0.0, nodeTag),
            unit: "ms",
            description: "Elapsed time between enqueue and PostgreSQL batch commit.");

        _meter.CreateObservableGauge(
            "chat.runtime.gc_pause_ms_total",
            () => new Measurement<double>(GC.GetTotalPauseDuration().TotalMilliseconds, nodeTag),
            unit: "ms",
            description: "Cumulative GC pause duration.");

        _meter.CreateObservableGauge(
            "chat.runtime.working_set_bytes",
            () => new Measurement<long>(Environment.WorkingSet, nodeTag),
            unit: "By",
            description: "Process working set memory in bytes.");
    }

    public void BindGauges(
        Func<long> activeConnections,
        Func<long> persistQueueDepth,
        Func<double> persistWriteLagMs)
    {
        _activeConnectionsProvider = activeConnections;
        _persistQueueDepthProvider = persistQueueDepth;
        _persistWriteLagMsProvider = persistWriteLagMs;
    }

    public void RecordMessageIn(string type) =>
        _messagesIn.Add(1, new KeyValuePair<string, object?>("type", type));

    public void RecordMessageOut(string type, long count = 1) =>
        _messagesOut.Add(count, new KeyValuePair<string, object?>("type", type));

    public void RecordSlowClientDisconnect() => _slowClientDisconnects.Add(1);
    public void RecordChannelBatchSize(int size) => _channelBatchSize.Record(size);
    public void RecordBatcherFlushDurationMs(double ms) => _batcherFlushDurationMs.Record(ms);
    public void RecordRedisPublishDurationMs(double ms) => _redisPublishDurationMs.Record(ms);

    public void Dispose() => _meter.Dispose();
}
