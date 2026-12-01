namespace Chat.Core;

public sealed class ChannelBatcherOptions
{
    /// <summary>
    /// Flush cadence for channel fan-out batches (100-150ms keeps latency low while amortizing serialization).
    /// </summary>
    public int FlushIntervalMs { get; init; } = 100;

    /// <summary>
    /// Maximum messages packed into a single "messages" SignalR broadcast frame.
    /// </summary>
    public int MaxBatchSize { get; init; } = 128;

    /// <summary>
    /// Bounded queue capacity; when full, sends fail fast with a retryable BackpressureException.
    /// </summary>
    public int QueueCapacity { get; init; } = 8192;
}
