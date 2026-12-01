namespace Chat.Core;

public sealed class PersistWriterOptions
{
    /// <summary>
    /// Flush interval (20-50ms) balances PostgreSQL batch efficiency with replay freshness.
    /// </summary>
    public int FlushIntervalMs { get; init; } = 30;

    /// <summary>
    /// Maximum messages written per single UNNEST bulk insert command.
    /// </summary>
    public int MaxBatchSize { get; init; } = 500;

    /// <summary>
    /// Bounded queue capacity; when full, sends fail fast with BackpressureException instead of silent drops.
    /// </summary>
    public int QueueCapacity { get; init; } = 16384;
}
