using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using Chat.Contracts;

namespace Chat.LoadGenerator;

/// <summary>
/// Runs "channel-only", "mixed", and "chaos" (mixed + post-run sequence continuity verification across node failure).
/// </summary>
public sealed class ChannelScenarioRunner
{
    private readonly CliOptions _options;
    private readonly HttpClient _http;

    public ChannelScenarioRunner(CliOptions options)
    {
        _options = options;

        var handler = new SocketsHttpHandler
        {
            MaxConnectionsPerServer = int.MaxValue,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
    }

    public async Task RunAsync(bool includeDms, bool verifyContinuity, CancellationToken ct)
    {
        var seedTarget = _options.Targets[0];
        var posters = Math.Max(1, _options.Posters);
        var listeners = Math.Max(1, _options.ChannelListeners);
        var dmPairs = includeDms ? _options.DmPairs : 0;
        var users = Math.Max(_options.Users, Math.Max(posters + listeners, dmPairs * 2));

        Console.WriteLine(
            $"[seed] POST {seedTarget}/dev/seed (users={users}, dmPairs={dmPairs}, posters={posters}, listeners={listeners}, reset={_options.ResetSeed})");

        var seedResp = await _http.PostAsJsonAsync($"{seedTarget}/dev/seed", new SeedRequest
        {
            Users = users,
            DmPairs = dmPairs,
            ChannelPosters = posters,
            ChannelListeners = listeners,
            Reset = _options.ResetSeed
        }, ct);

        seedResp.EnsureSuccessStatusCode();
        var seeded = await seedResp.Content.ReadFromJsonAsync<SeedResponse>(cancellationToken: ct)
                     ?? throw new InvalidOperationException("Empty /dev/seed response.");

        Console.WriteLine(
            $"[seed] Channel={seeded.ChannelId} posters={seeded.PosterIds.Count} listeners={seeded.ListenerIds.Count} dmPairs={seeded.DmPairs.Count} ({seeded.ElapsedMs}ms)");

        var uniqueUsers = new HashSet<Guid>();
        foreach (var id in seeded.PosterIds) uniqueUsers.Add(id);
        foreach (var id in seeded.ListenerIds) uniqueUsers.Add(id);
        foreach (var pair in seeded.DmPairs)
        {
            uniqueUsers.Add(pair.UserAId);
            uniqueUsers.Add(pair.UserBId);
        }

        var userList = uniqueUsers.ToList();

        Console.WriteLine($"[auth] Issuing {userList.Count} dev JWTs...");
        var tokens = new ConcurrentDictionary<Guid, string>();
        var tokenSw = Stopwatch.StartNew();

        await Parallel.ForEachAsync(
            userList,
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

        Console.WriteLine($"[ramp] Connecting {userList.Count} clients at {_options.RampPerSec}/sec across {_options.Targets.Count} target(s)...");
        var rampSw = Stopwatch.StartNew();
        var connectedCount = 0;
        var batchSize = Math.Max(1, _options.RampPerSec / 10);
        var tickDelay = TimeSpan.FromMilliseconds(100);

        for (var i = 0; i < userList.Count; i += batchSize)
        {
            ct.ThrowIfCancellationRequested();
            var sliceEnd = Math.Min(i + batchSize, userList.Count);
            var connectTasks = new List<Task>(sliceEnd - i);

            for (var j = i; j < sliceEnd; j++)
            {
                var userId = userList[j];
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

            if (sliceEnd % Math.Max(batchSize * 5, 100) == 0 || sliceEnd == userList.Count)
            {
                Console.WriteLine($"[ramp] Connected {connectedCount}/{userList.Count} ({rampSw.Elapsed.TotalSeconds:F1}s)");
            }

            if (sliceEnd < userList.Count)
            {
                await Task.Delay(tickDelay, ct);
            }
        }

        var padding = new string('x', Math.Max(1, _options.MsgSize - 24));
        Console.WriteLine(
            $"[run] Starting {_options.Scenario} for {_options.DurationSeconds}s (postRate={_options.PostRate}/s, dmRate={(includeDms ? _options.DmRate : 0)}/s)...");

        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        runCts.CancelAfter(TimeSpan.FromSeconds(_options.DurationSeconds));
        var runSw = Stopwatch.StartNew();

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

        var workerTasks = new List<Task>();

        var postIntervalMs = seeded.PosterIds.Count > 0 && _options.PostRate > 0
            ? Math.Max(1.0, (seeded.PosterIds.Count * 1000.0) / _options.PostRate)
            : 1000.0;

        foreach (var posterId in seeded.PosterIds)
        {
            if (!clients.TryGetValue(posterId, out var posterClient)) continue;

            workerTasks.Add(Task.Run(async () =>
            {
                await Task.Delay(Random.Shared.Next(0, (int)Math.Min(postIntervalMs, 2000)), runCts.Token);
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(postIntervalMs));

                while (await timer.WaitForNextTickAsync(runCts.Token))
                {
                    var payload = _options.SameProcessClock
                        ? string.Create(CultureInfo.InvariantCulture, $"sw:{Stopwatch.GetTimestamp()}|{padding}")
                        : string.Create(CultureInfo.InvariantCulture, $"utc:{DateTime.UtcNow.Ticks}|{padding}");

                    await posterClient.SendToChannelAsync(seeded.ChannelId, payload, runCts.Token);
                }
            }, CancellationToken.None));
        }

        if (includeDms && seeded.DmPairs.Count > 0 && _options.DmRate > 0)
        {
            var dmIntervalMs = Math.Max(1.0, (seeded.DmPairs.Count * 1000.0) / _options.DmRate);
            foreach (var pair in seeded.DmPairs)
            {
                if (!clients.TryGetValue(pair.UserAId, out var clientA) ||
                    !clients.TryGetValue(pair.UserBId, out var clientB))
                {
                    continue;
                }

                workerTasks.Add(Task.Run(async () =>
                {
                    await Task.Delay(Random.Shared.Next(0, (int)Math.Min(dmIntervalMs, 5000)), runCts.Token);
                    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(dmIntervalMs));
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
        }

        try { await Task.WhenAll(workerTasks); } catch (OperationCanceledException) { }
        try { await reporterTask; } catch (OperationCanceledException) { }

        // Allow in-flight DB persist batches to flush before continuity verification.
        await Task.Delay(verifyContinuity ? 1500 : 500, CancellationToken.None);
        runSw.Stop();

        if (verifyContinuity)
        {
            Console.WriteLine("[chaos] Replaying and verifying sequence continuity across all clients...");
            long totalUnresolvedGaps = 0;
            await Parallel.ForEachAsync(
                clients.Values,
                new ParallelOptions { MaxDegreeOfParallelism = 32, CancellationToken = CancellationToken.None },
                async (client, token) =>
                {
                    var gaps = await client.VerifyAndRecoverContinuityAsync(seeded.ChannelId, token);
                    Interlocked.Add(ref totalUnresolvedGaps, gaps);
                });

            Console.WriteLine($"[chaos] Continuity check complete: unresolvedGaps={totalUnresolvedGaps}");
        }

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
