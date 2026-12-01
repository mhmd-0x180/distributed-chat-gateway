using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using Chat.Contracts;

namespace Chat.LoadGenerator;

public sealed class DmScenarioRunner
{
    private readonly CliOptions _options;
    private readonly HttpClient _http;

    public DmScenarioRunner(CliOptions options)
    {
        _options = options;

        // Tune outbound sockets for high-concurrency token/seed calls.
        var handler = new SocketsHttpHandler
        {
            MaxConnectionsPerServer = int.MaxValue,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var seedTarget = _options.Targets[0];
        Console.WriteLine($"[seed] POST {seedTarget}/dev/seed (users={_options.Users}, dmPairs={_options.DmPairs}, reset={_options.ResetSeed})");

        var seedResp = await _http.PostAsJsonAsync($"{seedTarget}/dev/seed", new SeedRequest
        {
            Users = _options.Users,
            DmPairs = _options.DmPairs,
            ChannelListeners = _options.ChannelListeners,
            ChannelPosters = _options.Posters,
            Reset = _options.ResetSeed
        }, ct);

        seedResp.EnsureSuccessStatusCode();
        var seeded = await seedResp.Content.ReadFromJsonAsync<SeedResponse>(cancellationToken: ct)
                     ?? throw new InvalidOperationException("Empty /dev/seed response.");

        Console.WriteLine($"[seed] Created {seeded.DmPairs.Count} DM pairs in {seeded.ElapsedMs}ms.");

        // Collect all unique users needed for the DM pairs.
        var userIds = new List<Guid>(seeded.DmPairs.Count * 2);
        foreach (var pair in seeded.DmPairs)
        {
            userIds.Add(pair.UserAId);
            userIds.Add(pair.UserBId);
        }

        // Fetch dev JWTs in parallel (bounded concurrency).
        Console.WriteLine($"[auth] Issuing {userIds.Count} dev JWTs...");
        var tokens = new ConcurrentDictionary<Guid, string>();
        var tokenSw = Stopwatch.StartNew();

        await Parallel.ForEachAsync(
            userIds,
            new ParallelOptions { MaxDegreeOfParallelism = 32, CancellationToken = ct },
            async (userId, tokenCt) =>
            {
                var resp = await _http.PostAsJsonAsync($"{seedTarget}/dev/token", new DevTokenRequest { UserId = userId }, tokenCt);
                resp.EnsureSuccessStatusCode();
                var data = await resp.Content.ReadFromJsonAsync<DevTokenResponse>(cancellationToken: tokenCt);
                if (data is not null)
                {
                    tokens[userId] = data.AccessToken;
                }
            });

        Console.WriteLine($"[auth] Issued {tokens.Count} JWTs in {tokenSw.ElapsedMilliseconds}ms.");

        using var metrics = new MetricsRecorder(_options.ResultsDir, _options.Scenario);
        var clients = new ConcurrentDictionary<Guid, VirtualClient>();

        // Gradual ramp of WebSocket connections round-robin across target nodes.
        Console.WriteLine($"[ramp] Connecting {userIds.Count} clients at {_options.RampPerSec}/sec across {_options.Targets.Count} target(s)...");
        var rampSw = Stopwatch.StartNew();
        var connectedCount = 0;
        var batchSize = Math.Max(1, _options.RampPerSec / 10); // 100ms pacing ticks
        var tickDelay = TimeSpan.FromMilliseconds(100);

        for (var i = 0; i < userIds.Count; i += batchSize)
        {
            ct.ThrowIfCancellationRequested();
            var sliceEnd = Math.Min(i + batchSize, userIds.Count);
            var connectTasks = new List<Task>(sliceEnd - i);

            for (var j = i; j < sliceEnd; j++)
            {
                var userId = userIds[j];
                var target = _options.Targets[j % _options.Targets.Count];
                var client = new VirtualClient(userId, tokens[userId], target, _options.Targets, _http, metrics, _options.SameProcessClock);
                clients[userId] = client;

                connectTasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        await client.ConnectAsync(ct);
                        Interlocked.Increment(ref connectedCount);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[ramp] Connect failed for {userId}: {ex.Message}");
                    }
                }, ct));
            }

            await Task.WhenAll(connectTasks);

            if (sliceEnd % Math.Max(batchSize * 5, 100) == 0 || sliceEnd == userIds.Count)
            {
                Console.WriteLine($"[ramp] Connected {connectedCount}/{userIds.Count} ({rampSw.Elapsed.TotalSeconds:F1}s)");
            }

            if (sliceEnd < userIds.Count)
            {
                await Task.Delay(tickDelay, ct);
            }
        }

        // Pre-build padding string once to avoid per-message string allocations beyond timestamp formatting.
        var padding = new string('x', Math.Max(1, _options.MsgSize - 24));

        Console.WriteLine($"[run] Starting dm-only load for {_options.DurationSeconds}s at {_options.DmRate} msg/sec...");
        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        runCts.CancelAfter(TimeSpan.FromSeconds(_options.DurationSeconds));
        var runSw = Stopwatch.StartNew();

        // Background 1-second metrics reporter.
        var reporterTask = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            var sec = 0;
            while (await timer.WaitForNextTickAsync(runCts.Token))
            {
                sec++;
                var snap = metrics.FlushSecond(sec);
                Console.WriteLine(
                    $"[{snap.ElapsedSec,3}s] conns={snap.ActiveConnections} sent/s={snap.SentPerSec} del/s={snap.DeliveriesPerSec} " +
                    $"p50={snap.P50Ms:F2}ms p95={snap.P95Ms:F2}ms p99={snap.P99Ms:F2}ms max={snap.MaxMs:F2}ms err={snap.SendErrors} gaps={snap.GapsDetected}");
            }
        }, CancellationToken.None);

        // Paced DM sender loops: distribute total --dm-rate across active pairs.
        var pairList = seeded.DmPairs;
        var intervalMs = pairList.Count > 0 && _options.DmRate > 0
            ? Math.Max(1.0, (pairList.Count * 1000.0) / _options.DmRate)
            : 1000.0;

        var senderTasks = new List<Task>(pairList.Count);
        foreach (var pair in pairList)
        {
            if (!clients.TryGetValue(pair.UserAId, out var clientA) ||
                !clients.TryGetValue(pair.UserBId, out var clientB))
            {
                continue;
            }

            senderTasks.Add(Task.Run(async () =>
            {
                // Stagger start across one interval to avoid synchronized bursts.
                await Task.Delay(Random.Shared.Next(0, (int)Math.Min(intervalMs, 5000)), runCts.Token);
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(intervalMs));
                var flip = false;

                while (await timer.WaitForNextTickAsync(runCts.Token))
                {
                    var sender = flip ? clientB : clientA;
                    flip = !flip;

                    var payload = _options.SameProcessClock
                        ? string.Create(CultureInfo.InvariantCulture, $"sw:{Stopwatch.GetTimestamp()}|{padding}")
                        : string.Create(CultureInfo.InvariantCulture, $"utc:{DateTime.UtcNow.Ticks}|{padding}");

                    await sender.SendDirectAsync(pair.ConversationId, payload, runCts.Token);
                }
            }, CancellationToken.None));
        }

        try
        {
            await Task.WhenAll(senderTasks);
        }
        catch (OperationCanceledException)
        {
            // Expected when duration expires.
        }

        try
        {
            await reporterTask;
        }
        catch (OperationCanceledException)
        {
            // Expected when duration expires.
        }

        // Brief drain so in-flight deliveries land before closing.
        await Task.Delay(500, CancellationToken.None);
        runSw.Stop();

        await metrics.WriteSummaryAsync(_options, runSw.Elapsed.TotalSeconds);
        Console.WriteLine($"[done] CSV: {metrics.CsvPath}");
        Console.WriteLine($"[done] Summary: {metrics.SummaryPath}");

        Console.WriteLine("[cleanup] Disposing connections...");
        await Parallel.ForEachAsync(
            clients.Values,
            new ParallelOptions { MaxDegreeOfParallelism = 64 },
            async (client, _) => await client.DisposeAsync());
    }
}
