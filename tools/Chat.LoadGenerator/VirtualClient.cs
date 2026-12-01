using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Chat.Contracts;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Chat.LoadGenerator;

public sealed class VirtualClient : IAsyncDisposable
{
    /// <summary>
    /// O(1)-memory sequence tracker per conversation: keeps only the contiguous high-water mark
    /// and a small set of out-of-order seqs above it, so 10K virtual clients stay flat in RAM.
    /// </summary>
    private sealed class ConvTracker
    {
        public long HighestContiguousSeq;
        public long HighestSeenSeq;
        public HashSet<long>? OutOfOrderAboveContiguous;
    }

    private readonly Guid _userId;
    private readonly string _accessToken;
    private readonly IReadOnlyList<string> _allTargets;
    private readonly HttpClient _http;
    private readonly MetricsRecorder _metrics;
    private readonly bool _sameProcessClock;
    private readonly HubConnection _connection;

    private readonly ConcurrentDictionary<Guid, ConvTracker> _trackers = new();
    private readonly ConcurrentDictionary<Guid, int> _resyncScheduled = new();
    private long _disconnectTimestamp;

    public Guid UserId => _userId;
    public string TargetUrl { get; }

    public VirtualClient(
        Guid userId,
        string accessToken,
        string targetUrl,
        IReadOnlyList<string> allTargets,
        HttpClient http,
        MetricsRecorder metrics,
        bool sameProcessClock)
    {
        _userId = userId;
        _accessToken = accessToken;
        TargetUrl = targetUrl;
        _allTargets = allTargets;
        _http = http;
        _metrics = metrics;
        _sameProcessClock = sameProcessClock;

        _connection = new HubConnectionBuilder()
            .WithUrl($"{targetUrl}/hubs/chat", options =>
            {
                options.Transports = HttpTransportType.WebSockets;
                options.SkipNegotiation = true;
                options.AccessTokenProvider = () => Task.FromResult<string?>(_accessToken);
            })
            .AddMessagePackProtocol()
            .WithAutomaticReconnect(new JitteredRetryPolicy())
            .Build();

        _connection.On<ChatMessageDto>(HubEvents.Message, HandleIncomingMessage);
        _connection.On<ChatMessageDto[]>(HubEvents.Messages, HandleIncomingBatch);

        _connection.Reconnecting += _ =>
        {
            Volatile.Write(ref _disconnectTimestamp, Stopwatch.GetTimestamp());
            _metrics.OnDisconnected();
            return Task.CompletedTask;
        };

        _connection.Reconnected += async _ =>
        {
            var start = Volatile.Read(ref _disconnectTimestamp);
            var elapsedMs = start > 0 ? (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds : 0;
            _metrics.OnReconnected(elapsedMs);
            await ReplayAllTrackedConversationsAsync();
        };

        _connection.Closed += _ =>
        {
            _metrics.OnDisconnected();
            return Task.CompletedTask;
        };
    }

    public async Task ConnectAsync(CancellationToken ct)
    {
        await _connection.StartAsync(ct);
        _metrics.OnConnected();
    }

    public async Task JoinChannelAsync(Guid channelId, CancellationToken ct)
    {
        await _connection.InvokeAsync(HubMethods.JoinChannel, channelId, ct);
    }

    public async Task<AckDto?> SendDirectAsync(Guid conversationId, string body, CancellationToken ct)
    {
        var clientMsgId = Guid.NewGuid();
        _metrics.RecordSent();
        try
        {
            var ack = await _connection.InvokeAsync<AckDto>(
                HubMethods.SendDirect,
                conversationId,
                clientMsgId,
                body,
                ct);
            _metrics.RecordAck();
            RecordSelfSentSeq(conversationId, ack.Seq);
            return ack;
        }
        catch
        {
            _metrics.RecordSendError();
            return null;
        }
    }

    public async Task<AckDto?> SendToChannelAsync(Guid channelId, string body, CancellationToken ct)
    {
        var clientMsgId = Guid.NewGuid();
        _metrics.RecordSent();
        try
        {
            var ack = await _connection.InvokeAsync<AckDto>(
                HubMethods.SendToChannel,
                channelId,
                clientMsgId,
                body,
                ct);
            _metrics.RecordAck();
            return ack;
        }
        catch
        {
            _metrics.RecordSendError();
            return null;
        }
    }

    private void RecordSelfSentSeq(Guid conversationId, long seq)
    {
        var tracker = _trackers.GetOrAdd(conversationId, static _ => new ConvTracker());
        lock (tracker)
        {
            TryRecordSeqLocked(tracker, seq, out _, out _);
        }
    }

    public async Task<long> VerifyAndRecoverContinuityAsync(Guid? channelId, CancellationToken ct)
    {
        foreach (var (convId, tracker) in _trackers)
        {
            long startAfter;
            lock (tracker)
            {
                startAfter = tracker.HighestContiguousSeq;
            }

            var isChannel = channelId.HasValue && convId == channelId.Value;
            await RecoverViaRestAsync(convId, startAfter, isChannel, ct);
        }

        long unresolvedGaps = 0;
        foreach (var (_, tracker) in _trackers)
        {
            lock (tracker)
            {
                if (tracker.HighestSeenSeq > tracker.HighestContiguousSeq)
                {
                    var presentAbove = tracker.OutOfOrderAboveContiguous?.Count ?? 0;
                    unresolvedGaps += (tracker.HighestSeenSeq - tracker.HighestContiguousSeq) - presentAbove;
                }
            }
        }

        return unresolvedGaps;
    }

    private void HandleIncomingBatch(ChatMessageDto[] batch)
    {
        for (var i = 0; i < batch.Length; i++)
        {
            HandleIncomingMessage(batch[i]);
        }
    }

    private void HandleIncomingMessage(ChatMessageDto msg)
    {
        var tracker = _trackers.GetOrAdd(msg.ConversationId, static _ => new ConvTracker());
        long gapAfterSeq = 0;
        long missingCount = 0;
        bool isDuplicate;

        lock (tracker)
        {
            isDuplicate = !TryRecordSeqLocked(tracker, msg.Seq, out gapAfterSeq, out missingCount);
        }

        if (isDuplicate)
        {
            _metrics.RecordDuplicate();
            return;
        }

        _metrics.RecordDelivery();
        RecordEndToEndLatency(msg.Body);

        if (missingCount > 0)
        {
            ScheduleDelayedGapRecovery(msg.ConversationId, gapAfterSeq);
        }
    }

    private void ScheduleDelayedGapRecovery(Guid conversationId, long expectedAfterSeq)
    {
        // Allow at most one pending reorder check per conversation.
        if (!_resyncScheduled.TryAdd(conversationId, 1))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                // 250ms absorbs normal cross-node 100ms ChannelBatcher reordering without hitting Postgres.
                await Task.Delay(250);

                if (!_trackers.TryGetValue(conversationId, out var tracker))
                {
                    return;
                }

                long currentContiguous;
                long unresolvedMissing;
                lock (tracker)
                {
                    currentContiguous = tracker.HighestContiguousSeq;
                    var presentAbove = tracker.OutOfOrderAboveContiguous?.Count ?? 0;
                    unresolvedMissing = Math.Max(0, (tracker.HighestSeenSeq - currentContiguous) - presentAbove);
                }

                if (unresolvedMissing > 0 && currentContiguous <= expectedAfterSeq)
                {
                    _metrics.RecordGapDetected(unresolvedMissing);
                    await RecoverGapAsync(conversationId, currentContiguous);
                }
            }
            finally
            {
                _resyncScheduled.TryRemove(conversationId, out _);
            }
        });
    }

    private static bool TryRecordSeqLocked(ConvTracker tracker, long seq, out long gapAfterSeq, out long missingCount)
    {
        gapAfterSeq = 0;
        missingCount = 0;

        if (seq <= 0)
        {
            return false;
        }

        if (tracker.HighestSeenSeq == 0)
        {
            tracker.HighestContiguousSeq = seq;
            tracker.HighestSeenSeq = seq;
            return true;
        }

        if (seq <= tracker.HighestContiguousSeq)
        {
            return false;
        }

        if (seq == tracker.HighestContiguousSeq + 1)
        {
            tracker.HighestContiguousSeq = seq;
            if (seq > tracker.HighestSeenSeq)
            {
                tracker.HighestSeenSeq = seq;
            }

            AdvanceContiguousLocked(tracker);
            return true;
        }

        tracker.OutOfOrderAboveContiguous ??= new HashSet<long>();
        if (!tracker.OutOfOrderAboveContiguous.Add(seq))
        {
            return false;
        }

        if (seq > tracker.HighestSeenSeq)
        {
            var prevHighest = tracker.HighestSeenSeq;
            tracker.HighestSeenSeq = seq;
            if (seq > prevHighest + 1)
            {
                gapAfterSeq = tracker.HighestContiguousSeq;
                missingCount = seq - prevHighest - 1;
            }
        }

        AdvanceContiguousLocked(tracker);
        return true;
    }

    private static void AdvanceContiguousLocked(ConvTracker tracker)
    {
        var set = tracker.OutOfOrderAboveContiguous;
        if (set is null || set.Count == 0)
        {
            return;
        }

        while (set.Remove(tracker.HighestContiguousSeq + 1))
        {
            tracker.HighestContiguousSeq++;
        }
    }

    private void RecordEndToEndLatency(string body)
    {
        var sep = body.IndexOf('|');
        if (sep <= 3) return;

        var header = body.AsSpan(0, sep);
        if (_sameProcessClock && header.StartsWith("sw:", StringComparison.Ordinal))
        {
            if (long.TryParse(header[3..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sentTs))
            {
                var elapsedMicros = (long)Stopwatch.GetElapsedTime(sentTs).TotalMicroseconds;
                _metrics.RecordLatencyMicros(elapsedMicros);
            }
        }
        else if (header.StartsWith("utc:", StringComparison.Ordinal))
        {
            if (long.TryParse(header[4..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sentUtcTicks))
            {
                var elapsedMicros = (DateTime.UtcNow.Ticks - sentUtcTicks) / 10;
                if (elapsedMicros >= 0)
                {
                    _metrics.RecordLatencyMicros(elapsedMicros);
                }
            }
        }
    }

    private async Task RecoverGapAsync(Guid conversationId, long afterSeq)
    {
        try
        {
            var missed = await _connection.InvokeAsync<List<ChatMessageDto>>(
                HubMethods.Resync,
                conversationId,
                afterSeq);

            ApplyReplay(missed);
        }
        catch
        {
            await RecoverViaRestAsync(conversationId, afterSeq, isChannel: false, CancellationToken.None);
        }
    }

    private async Task RecoverViaRestAsync(Guid conversationId, long afterSeq, bool isChannel, CancellationToken ct)
    {
        var cursor = afterSeq;
        foreach (var target in _allTargets)
        {
            try
            {
                while (true)
                {
                    using var req = new HttpRequestMessage(
                        HttpMethod.Get,
                        $"{target}/conversations/{conversationId}/messages?afterSeq={cursor}&limit=100");
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);

                    using var resp = await _http.SendAsync(req, ct);
                    if (!resp.IsSuccessStatusCode) break;

                    var page = await resp.Content.ReadFromJsonAsync<List<ChatMessageDto>>(cancellationToken: ct);
                    if (page is null || page.Count == 0) return;

                    if (isChannel)
                    {
                        // Server intentionally caps channel replay to the latest 100 messages.
                        // Advance the baseline to page[0].Seq - 1 so older capped messages are not counted as loss,
                        // while still catching any real gap inside the returned window.
                        var tracker = _trackers.GetOrAdd(conversationId, static _ => new ConvTracker());
                        lock (tracker)
                        {
                            if (page[0].Seq > tracker.HighestContiguousSeq + 1)
                            {
                                tracker.HighestContiguousSeq = page[0].Seq - 1;
                                tracker.OutOfOrderAboveContiguous?.RemoveWhere(s => s <= tracker.HighestContiguousSeq);
                            }
                        }
                    }

                    ApplyReplay(page);
                    cursor = page[^1].Seq;
                    if (isChannel || page.Count < 100) return;
                }
            }
            catch
            {
                // Node may be down (chaos scenario); try next surviving node.
            }
        }
    }

    private void ApplyReplay(IReadOnlyList<ChatMessageDto> replayed)
    {
        long recovered = 0;
        foreach (var msg in replayed)
        {
            var tracker = _trackers.GetOrAdd(msg.ConversationId, static _ => new ConvTracker());
            lock (tracker)
            {
                if (TryRecordSeqLocked(tracker, msg.Seq, out _, out _))
                {
                    recovered++;
                }
            }
        }

        if (recovered > 0)
        {
            _metrics.RecordGapRecovered(recovered);
        }
    }

    private async Task ReplayAllTrackedConversationsAsync()
    {
        foreach (var (convId, tracker) in _trackers)
        {
            long afterSeq;
            lock (tracker)
            {
                afterSeq = tracker.HighestContiguousSeq;
            }

            await RecoverGapAsync(convId, afterSeq);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync();
    }
}
