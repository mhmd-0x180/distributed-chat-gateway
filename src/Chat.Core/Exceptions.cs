namespace Chat.Core;

public sealed class RateLimitExceededException : Exception
{
    public RateLimitExceededException(string message) : base(message) { }
}

/// <summary>
/// Thrown when a bounded internal queue (batcher or persist writer) is full.
/// Clients should treat this as retryable with backoff rather than silent message loss.
/// </summary>
public sealed class BackpressureException : Exception
{
    public BackpressureException(string message) : base(message) { }
}
