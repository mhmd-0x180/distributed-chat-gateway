using System.Diagnostics;
using System.Threading.Channels;
using Chat.Contracts;
using Chat.Core.Interfaces;

namespace Chat.Core.Services;

/// <summary>
/// Collects channel messages into a bounded queue and flushes one array per channel every FlushIntervalMs.
/// Batching lets each gateway node serialize a single MessagePack frame once per flush instead of once per message.
/// </summary>
public sealed class ChannelBatcher
{
    private readonly IMessageRouter _router;
    private readonly ChannelBatcherOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ChatMetrics? _metrics;
    private readonly Channel<ChatMessageDto> _queue;

    private readonly Dictionary<Guid, List<ChatMessageDto>> _buffers = new();
    private long _queuedCount;

    public long QueueDepth => Math.Max(0, Volatile.Read(ref _queuedCount));

    public ChannelBatcher(
        IMessageRouter router,
        ChannelBatcherOptions options,
        TimeProvider? timeProvider = null,
        ChatMetrics? metrics = null)
    {
        _router = router;
        _options = options;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _metrics = metrics;

        _queue = Channel.CreateBounded<ChatMessageDto>(new BoundedChannelOptions(Math.Max(1, options.QueueCapacity))
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
    }

    public bool TryEnqueue(ChatMessageDto message)
    {
        if (!_queue.Writer.TryWrite(message))
        {
            return false;
        }

        Interlocked.Increment(ref _queuedCount);
        return true;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var interval = TimeSpan.FromMilliseconds(Math.Max(10, _options.FlushIntervalMs));
        using var timer = new PeriodicTimer(interval, _timeProvider);

        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                await FlushOnceAsync(ct);
            }
        }
        catch (OperationCanceledException)
        {
            await FlushOnceAsync(CancellationToken.None);
        }
    }

    public async Task<int> FlushOnceAsync(CancellationToken ct = default)
    {
        var startTs = Stopwatch.GetTimestamp();
        var drained = 0;

        while (_queue.Reader.TryRead(out var msg))
        {
            Interlocked.Decrement(ref _queuedCount);
            drained++;

            if (!_buffers.TryGetValue(msg.ConversationId, out var list))
            {
                list = new List<ChatMessageDto>(Math.Min(64, _options.MaxBatchSize));
                _buffers[msg.ConversationId] = list;
            }

            list.Add(msg);
        }

        if (drained == 0)
        {
            return 0;
        }

        var maxBatch = Math.Max(1, _options.MaxBatchSize);

        foreach (var (channelId, list) in _buffers)
        {
            if (list.Count == 0)
            {
                continue;
            }

            if (list.Count <= maxBatch)
            {
                var batch = list.ToArray();
                list.Clear();
                _metrics?.RecordChannelBatchSize(batch.Length);
                await _router.RouteChannelBatchAsync(channelId, batch, ct);
            }
            else
            {
                var offset = 0;
                while (offset < list.Count)
                {
                    var len = Math.Min(maxBatch, list.Count - offset);
                    var batch = new ChatMessageDto[len];
                    list.CopyTo(offset, batch, 0, len);
                    offset += len;
                    _metrics?.RecordChannelBatchSize(batch.Length);
                    await _router.RouteChannelBatchAsync(channelId, batch, ct);
                }

                list.Clear();
            }
        }

        _metrics?.RecordBatcherFlushDurationMs(Stopwatch.GetElapsedTime(startTs).TotalMilliseconds);
        return drained;
    }
}
