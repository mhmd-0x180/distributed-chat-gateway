using System.Diagnostics;
using System.Threading.Channels;
using Chat.Contracts;
using Chat.Core;
using Chat.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace Chat.Infrastructure.Persistence;

/// <summary>
/// Asynchronous batched PostgreSQL message store backed by a shared NpgsqlDataSource.
/// Flushes immediately when QueueDepth reaches MaxBatchSize, or every FlushIntervalMs under light load,
/// using UNNEST + ON CONFLICT DO NOTHING for high throughput and idempotency.
/// </summary>
public sealed class PostgresMessageStore : IMessageStore, IPersistMetrics, IDisposable
{
    private readonly record struct PersistItem(ChatMessageDto Message, long EnqueuedTimestamp);

    private const string BulkInsertSql = """
        INSERT INTO messages (conversation_id, seq, id, sender_id, client_msg_id, body, created_at)
        SELECT * FROM unnest(@conv_ids, @seqs, @ids, @sender_ids, @client_msg_ids, @bodies, @created_ats)
        ON CONFLICT DO NOTHING;
        """;

    private readonly NpgsqlDataSource _dataSource;
    private readonly PersistWriterOptions _options;
    private readonly ILogger<PostgresMessageStore> _logger;
    private readonly Channel<PersistItem> _queue;
    private readonly SemaphoreSlim _flushSignal = new(0, 1);

    private long _queueDepth;
    private long _lastWriteLagMicros;
    private long _totalPersisted;
    private long _totalFlushErrors;

    public long QueueDepth => Math.Max(0, Volatile.Read(ref _queueDepth));
    public double LastWriteLagMs => Volatile.Read(ref _lastWriteLagMicros) / 1000.0;
    public long TotalPersisted => Volatile.Read(ref _totalPersisted);
    public long TotalFlushErrors => Volatile.Read(ref _totalFlushErrors);

    public PostgresMessageStore(
        string connectionString,
        PersistWriterOptions options,
        ILogger<PostgresMessageStore> logger)
    {
        _dataSource = NpgsqlDataSource.Create(connectionString);
        _options = options;
        _logger = logger;

        _queue = Channel.CreateBounded<PersistItem>(new BoundedChannelOptions(Math.Max(1, options.QueueCapacity))
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
    }

    public ValueTask EnqueuePersistAsync(ChatMessageDto message, CancellationToken ct = default)
    {
        var item = new PersistItem(message, Stopwatch.GetTimestamp());
        if (!_queue.Writer.TryWrite(item))
        {
            throw new BackpressureException("Persist queue is full; retry shortly.");
        }

        var depth = Interlocked.Increment(ref _queueDepth);

        // Wake the writer immediately once a full batch is ready instead of waiting for FlushIntervalMs.
        if (depth >= _options.MaxBatchSize && _flushSignal.CurrentCount == 0)
        {
            try { _flushSignal.Release(); } catch (SemaphoreFullException) { }
        }

        return ValueTask.CompletedTask;
    }

    public async Task RunWriterAsync(CancellationToken stoppingToken)
    {
        var maxBatch = Math.Max(1, _options.MaxBatchSize);
        var interval = TimeSpan.FromMilliseconds(Math.Max(5, _options.FlushIntervalMs));
        var buffer = new List<PersistItem>(maxBatch);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await _flushSignal.WaitAsync(interval, stoppingToken);
                await DrainAndFlushAsync(buffer, maxBatch, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Graceful shutdown: drain every remaining queued message before exiting.
            _queue.Writer.TryComplete();
            await DrainAndFlushAsync(buffer, maxBatch, CancellationToken.None);
        }
    }

    private async Task DrainAndFlushAsync(List<PersistItem> buffer, int maxBatch, CancellationToken ct)
    {
        while (true)
        {
            buffer.Clear();
            while (buffer.Count < maxBatch && _queue.Reader.TryRead(out var item))
            {
                Interlocked.Decrement(ref _queueDepth);
                buffer.Add(item);
            }

            if (buffer.Count == 0)
            {
                break;
            }

            await WriteBatchWithRetryAsync(buffer, ct);
        }
    }

    private async Task WriteBatchWithRetryAsync(List<PersistItem> batch, CancellationToken ct)
    {
        const int maxAttempts = 3;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                var count = batch.Count;
                var convIds = new Guid[count];
                var seqs = new long[count];
                var ids = new Guid[count];
                var senderIds = new Guid[count];
                var clientMsgIds = new Guid[count];
                var bodies = new string[count];
                var createdAts = new DateTime[count];

                var oldestTimestamp = batch[0].EnqueuedTimestamp;

                for (var i = 0; i < count; i++)
                {
                    var m = batch[i].Message;
                    if (batch[i].EnqueuedTimestamp < oldestTimestamp)
                    {
                        oldestTimestamp = batch[i].EnqueuedTimestamp;
                    }

                    convIds[i] = m.ConversationId;
                    seqs[i] = m.Seq;
                    ids[i] = Guid.NewGuid();
                    senderIds[i] = m.SenderId;
                    clientMsgIds[i] = m.ClientMsgId;
                    bodies[i] = m.Body;
                    createdAts[i] = new DateTime(m.SentAtUtcTicks, DateTimeKind.Utc);
                }

                await using var cmd = _dataSource.CreateCommand(BulkInsertSql);
                cmd.Parameters.Add(new NpgsqlParameter("conv_ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = convIds });
                cmd.Parameters.Add(new NpgsqlParameter("seqs", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = seqs });
                cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = ids });
                cmd.Parameters.Add(new NpgsqlParameter("sender_ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = senderIds });
                cmd.Parameters.Add(new NpgsqlParameter("client_msg_ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = clientMsgIds });
                cmd.Parameters.Add(new NpgsqlParameter("bodies", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = bodies });
                cmd.Parameters.Add(new NpgsqlParameter("created_ats", NpgsqlDbType.Array | NpgsqlDbType.TimestampTz) { Value = createdAts });

                await cmd.ExecuteNonQueryAsync(ct);

                var lagMicros = (long)Stopwatch.GetElapsedTime(oldestTimestamp).TotalMicroseconds;
                Volatile.Write(ref _lastWriteLagMicros, Math.Max(0, lagMicros));
                Interlocked.Add(ref _totalPersisted, count);
                return;
            }
            catch (Exception ex) when (attempt < maxAttempts)
            {
                Interlocked.Increment(ref _totalFlushErrors);
                _logger.LogWarning(ex, "Persist batch write failed (attempt {Attempt}/{Max}, size={Size}); retrying.",
                    attempt, maxAttempts, batch.Count);
                await Task.Delay(TimeSpan.FromMilliseconds(50 * attempt), ct);
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _totalFlushErrors);
                _logger.LogError(ex, "Persist batch write permanently failed after {Max} attempts (size={Size}).",
                    maxAttempts, batch.Count);
            }
        }
    }

    public async Task<IReadOnlyList<ChatMessageDto>> GetAfterSeqAsync(
        Guid conversationId,
        long afterSeq,
        int limit,
        bool capToLatest = false,
        CancellationToken ct = default)
    {
        var clampedLimit = Math.Clamp(limit, 1, 100);

        var sql = capToLatest
            ? """
              SELECT conversation_id, seq, sender_id, client_msg_id, body, created_at
              FROM (
                  SELECT conversation_id, seq, sender_id, client_msg_id, body, created_at
                  FROM messages
                  WHERE conversation_id = @convId AND seq > @afterSeq
                  ORDER BY seq DESC
                  LIMIT @limit
              ) latest
              ORDER BY seq ASC;
              """
            : """
              SELECT conversation_id, seq, sender_id, client_msg_id, body, created_at
              FROM messages
              WHERE conversation_id = @convId AND seq > @afterSeq
              ORDER BY seq ASC
              LIMIT @limit;
              """;

        await using var cmd = _dataSource.CreateCommand(sql);
        cmd.Parameters.AddWithValue("convId", conversationId);
        cmd.Parameters.AddWithValue("afterSeq", afterSeq);
        cmd.Parameters.AddWithValue("limit", clampedLimit);

        var results = new List<ChatMessageDto>(clampedLimit);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            results.Add(new ChatMessageDto
            {
                ConversationId = reader.GetGuid(0),
                Seq = reader.GetInt64(1),
                SenderId = reader.GetGuid(2),
                ClientMsgId = reader.GetGuid(3),
                Body = reader.GetString(4),
                SentAtUtcTicks = reader.GetDateTime(5).ToUniversalTime().Ticks
            });
        }

        return results;
    }

    public async Task<long> GetMaxSeqAsync(Guid conversationId, CancellationToken ct = default)
    {
        await using var cmd = _dataSource.CreateCommand(
            "SELECT COALESCE(MAX(seq), 0) FROM messages WHERE conversation_id = @convId;");
        cmd.Parameters.AddWithValue("convId", conversationId);

        var result = await cmd.ExecuteScalarAsync(ct);
        return result is long max ? max : 0L;
    }

    public void Dispose()
    {
        _flushSignal.Dispose();
        _dataSource.Dispose();
    }
}
