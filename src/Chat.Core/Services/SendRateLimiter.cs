using System.Collections.Concurrent;

namespace Chat.Core.Services;

/// <summary>
/// Per-node fixed 1-second window rate limiter for user and channel sends.
/// Uses per-key locking to avoid global contention on the hot path and TimeProvider for deterministic unit tests.
/// </summary>
public sealed class SendRateLimiter
{
    private sealed class WindowCounter
    {
        public long SecondBucket;
        public int Count;
    }

    private readonly RateLimitOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<Guid, WindowCounter> _userWindows = new();
    private readonly ConcurrentDictionary<Guid, WindowCounter> _channelWindows = new();

    public SendRateLimiter(RateLimitOptions options, TimeProvider? timeProvider = null)
    {
        _options = options;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public bool TryAcquireUser(Guid userId)
    {
        if (!_options.Enabled || _options.UserMessagesPerSecond <= 0)
        {
            return true;
        }

        return TryAcquire(_userWindows, userId, _options.UserMessagesPerSecond);
    }

    public bool TryAcquireChannel(Guid channelId)
    {
        if (!_options.Enabled || _options.ChannelMessagesPerSecond <= 0)
        {
            return true;
        }

        return TryAcquire(_channelWindows, channelId, _options.ChannelMessagesPerSecond);
    }

    private bool TryAcquire(ConcurrentDictionary<Guid, WindowCounter> table, Guid key, int limit)
    {
        var bucket = _timeProvider.GetUtcNow().ToUnixTimeSeconds();
        var counter = table.GetOrAdd(key, static _ => new WindowCounter());

        lock (counter)
        {
            if (counter.SecondBucket != bucket)
            {
                counter.SecondBucket = bucket;
                counter.Count = 1;
                return true;
            }

            if (counter.Count >= limit)
            {
                return false;
            }

            counter.Count++;
            return true;
        }
    }
}
