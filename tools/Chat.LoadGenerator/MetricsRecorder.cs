using System.Globalization;
using System.Text.Json;
using HdrHistogram;

namespace Chat.LoadGenerator;

public sealed class MetricsRecorder : IDisposable
{
    private const long MaxTrackableMicros = 60_000_000; // 60 seconds

    private readonly object _histLock = new();
    private readonly LongHistogram _intervalHist = new(MaxTrackableMicros, 3);
    private readonly LongHistogram _totalHist = new(MaxTrackableMicros, 3);
    private readonly StreamWriter _csvWriter;

    private long _activeConnections;
    private long _messagesSent;
    private long _acksReceived;
    private long _sendErrors;
    private long _deliveriesReceived;
    private long _duplicatesReceived;
    private long _gapsDetected;
    private long _gapsRecovered;
    private long _disconnects;
    private long _reconnects;
    private long _totalReconnectMs;

    private long _prevSent;
    private long _prevDeliveries;

    public string CsvPath { get; }
    public string SummaryPath { get; }

    public MetricsRecorder(string resultsDir, string scenario)
    {
        Directory.CreateDirectory(resultsDir);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        CsvPath = Path.Combine(resultsDir, $"{stamp}_{scenario}.csv");
        SummaryPath = Path.Combine(resultsDir, $"{stamp}_{scenario}_summary.json");

        _csvWriter = new StreamWriter(CsvPath, append: false);
        _csvWriter.WriteLine(
            "utc_timestamp,elapsed_sec,active_conns,sent_per_sec,deliveries_per_sec,total_sent,total_acks,total_deliveries,send_errors,duplicates,gaps_detected,gaps_recovered,disconnects,p50_ms,p95_ms,p99_ms,max_ms");
        _csvWriter.Flush();
    }

    public void OnConnected() => Interlocked.Increment(ref _activeConnections);
    public void OnDisconnected()
    {
        Interlocked.Decrement(ref _activeConnections);
        Interlocked.Increment(ref _disconnects);
    }

    public void OnReconnected(long reconnectDurationMs)
    {
        Interlocked.Increment(ref _activeConnections);
        Interlocked.Increment(ref _reconnects);
        Interlocked.Add(ref _totalReconnectMs, reconnectDurationMs);
    }

    public void RecordSent() => Interlocked.Increment(ref _messagesSent);
    public void RecordAck() => Interlocked.Increment(ref _acksReceived);
    public void RecordSendError() => Interlocked.Increment(ref _sendErrors);
    public void RecordDelivery() => Interlocked.Increment(ref _deliveriesReceived);
    public void RecordDuplicate() => Interlocked.Increment(ref _duplicatesReceived);
    public void RecordGapDetected(long count) => Interlocked.Add(ref _gapsDetected, count);
    public void RecordGapRecovered(long count) => Interlocked.Add(ref _gapsRecovered, count);

    public void RecordLatencyMicros(long micros)
    {
        var clamped = Math.Clamp(micros, 0, MaxTrackableMicros);
        lock (_histLock)
        {
            _intervalHist.RecordValue(clamped);
            _totalHist.RecordValue(clamped);
        }
    }

    public IntervalSnapshot FlushSecond(int elapsedSec)
    {
        var active = Volatile.Read(ref _activeConnections);
        var sent = Volatile.Read(ref _messagesSent);
        var acks = Volatile.Read(ref _acksReceived);
        var errors = Volatile.Read(ref _sendErrors);
        var deliveries = Volatile.Read(ref _deliveriesReceived);
        var dupes = Volatile.Read(ref _duplicatesReceived);
        var gapsDet = Volatile.Read(ref _gapsDetected);
        var gapsRec = Volatile.Read(ref _gapsRecovered);
        var disconnects = Volatile.Read(ref _disconnects);

        var sentPerSec = sent - _prevSent;
        var delPerSec = deliveries - _prevDeliveries;
        _prevSent = sent;
        _prevDeliveries = deliveries;

        double p50 = 0, p95 = 0, p99 = 0, max = 0;
        lock (_histLock)
        {
            if (_intervalHist.TotalCount > 0)
            {
                p50 = _intervalHist.GetValueAtPercentile(50.0) / 1000.0;
                p95 = _intervalHist.GetValueAtPercentile(95.0) / 1000.0;
                p99 = _intervalHist.GetValueAtPercentile(99.0) / 1000.0;
                max = _intervalHist.GetMaxValue() / 1000.0;
                _intervalHist.Reset();
            }
        }

        var line = string.Format(
            CultureInfo.InvariantCulture,
            "{0:O},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10},{11},{12},{13:F3},{14:F3},{15:F3},{16:F3}",
            DateTime.UtcNow, elapsedSec, active, sentPerSec, delPerSec, sent, acks, deliveries,
            errors, dupes, gapsDet, gapsRec, disconnects, p50, p95, p99, max);

        _csvWriter.WriteLine(line);
        _csvWriter.Flush();

        return new IntervalSnapshot(elapsedSec, active, sentPerSec, delPerSec, errors, gapsDet, p50, p95, p99, max);
    }

    public async Task WriteSummaryAsync(CliOptions options, double totalElapsedSeconds)
    {
        double p50 = 0, p95 = 0, p99 = 0, max = 0;
        long latencySamples;
        lock (_histLock)
        {
            latencySamples = _totalHist.TotalCount;
            if (latencySamples > 0)
            {
                p50 = _totalHist.GetValueAtPercentile(50.0) / 1000.0;
                p95 = _totalHist.GetValueAtPercentile(95.0) / 1000.0;
                p99 = _totalHist.GetValueAtPercentile(99.0) / 1000.0;
                max = _totalHist.GetMaxValue() / 1000.0;
            }
        }

        var sent = Volatile.Read(ref _messagesSent);
        var deliveries = Volatile.Read(ref _deliveriesReceived);
        var reconnects = Volatile.Read(ref _reconnects);
        var avgReconnectMs = reconnects > 0 ? Volatile.Read(ref _totalReconnectMs) / (double)reconnects : 0.0;

        var summary = new
        {
            utcCompletedAt = DateTime.UtcNow,
            scenario = options.Scenario,
            targets = options.Targets,
            users = options.Users,
            dmPairs = options.DmPairs,
            targetDmRatePerSec = options.DmRate,
            msgSizeBytes = options.MsgSize,
            sameProcessClock = options.SameProcessClock,
            durationSeconds = Math.Round(totalElapsedSeconds, 2),
            messagesSent = sent,
            acksReceived = Volatile.Read(ref _acksReceived),
            sendErrors = Volatile.Read(ref _sendErrors),
            deliveriesReceived = deliveries,
            avgDeliveriesPerSec = totalElapsedSeconds > 0 ? Math.Round(deliveries / totalElapsedSeconds, 2) : 0,
            duplicatesReceived = Volatile.Read(ref _duplicatesReceived),
            gapsDetected = Volatile.Read(ref _gapsDetected),
            gapsRecovered = Volatile.Read(ref _gapsRecovered),
            disconnects = Volatile.Read(ref _disconnects),
            reconnects,
            avgReconnectMs = Math.Round(avgReconnectMs, 2),
            latencySamples,
            latencyMs = new
            {
                p50 = Math.Round(p50, 3),
                p95 = Math.Round(p95, 3),
                p99 = Math.Round(p99, 3),
                max = Math.Round(max, 3)
            },
            csvFile = CsvPath
        };

        var json = JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(SummaryPath, json);
    }

    public void Dispose()
    {
        _csvWriter.Dispose();
    }
}

public readonly record struct IntervalSnapshot(
    int ElapsedSec,
    long ActiveConnections,
    long SentPerSec,
    long DeliveriesPerSec,
    long SendErrors,
    long GapsDetected,
    double P50Ms,
    double P95Ms,
    double P99Ms,
    double MaxMs);
