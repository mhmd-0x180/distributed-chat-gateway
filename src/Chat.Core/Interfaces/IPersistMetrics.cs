namespace Chat.Core.Interfaces;

/// <summary>
/// Exposes persist writer queue depth and write lag for /health and OpenTelemetry (Phase 7).
/// </summary>
public interface IPersistMetrics
{
    long QueueDepth { get; }
    double LastWriteLagMs { get; }
    long TotalPersisted { get; }
    long TotalFlushErrors { get; }
}
