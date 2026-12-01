using Microsoft.AspNetCore.SignalR.Client;

namespace Chat.LoadGenerator;

/// <summary>
/// Exponential backoff with full random jitter to prevent reconnect storms after a node crash.
/// </summary>
public sealed class JitteredRetryPolicy : IRetryPolicy
{
    private static readonly TimeSpan BaseDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(10);

    public TimeSpan? NextRetryDelay(RetryContext retryContext)
    {
        var expMs = BaseDelay.TotalMilliseconds * Math.Pow(2, Math.Min(retryContext.PreviousRetryCount, 8));
        var cappedMs = Math.Min(expMs, MaxDelay.TotalMilliseconds);
        var jitteredMs = Random.Shared.NextDouble() * cappedMs;
        return TimeSpan.FromMilliseconds(Math.Max(50, jitteredMs));
    }
}
