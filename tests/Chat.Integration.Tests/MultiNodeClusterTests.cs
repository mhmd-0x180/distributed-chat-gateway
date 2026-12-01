using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Chat.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;
using Xunit;

namespace Chat.Integration.Tests;

/// <summary>
/// Full distributed integration suite: 2 independent gateway nodes + real Redis + real PostgreSQL via Testcontainers.
/// Verifies cross-node DMs, cross-node channel fan-out, dedupe idempotency, sequencer cold-start seeding,
/// and zero message loss via replay when a node is down.
/// </summary>
public sealed class MultiNodeClusterTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine")
        .WithDatabase("chat")
        .WithUsername("chat")
        .WithPassword("chat_test_pass")
        .Build();

    private readonly RedisContainer _redis = new RedisBuilder()
        .WithImage("redis:7-alpine")
        .Build();

    private WebApplicationFactory<Program> _node1 = null!;
    private WebApplicationFactory<Program> _node2 = null!;

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(), _redis.StartAsync());

        _node1 = CreateNodeFactory("node-1", "Custom");
        _node2 = CreateNodeFactory("node-2", "Custom");

        // Trigger startup + migrations sequentially so both nodes do not race on InitialCreate.
        // Set env vars around each factory's first host boot because WebApplicationFactory's
        // ConfigureAppConfiguration runs inside builder.Build(), after Program.cs reads builder.Configuration.
        Environment.SetEnvironmentVariable("POSTGRES_CONNECTION", _postgres.GetConnectionString());
        Environment.SetEnvironmentVariable("REDIS_CONNECTION", _redis.GetConnectionString());
        Environment.SetEnvironmentVariable("ROUTING_MODE", "Custom");
        Environment.SetEnvironmentVariable("OTEL_CONSOLE_EXPORTER", "false");
        try
        {
            Environment.SetEnvironmentVariable("NODE_ID", "node-1");
            using var c1 = _node1.CreateClient();
            var h1 = await c1.GetAsync("/health/ready");
            h1.EnsureSuccessStatusCode();

            Environment.SetEnvironmentVariable("NODE_ID", "node-2");
            using var c2 = _node2.CreateClient();
            var h2 = await c2.GetAsync("/health/ready");
            h2.EnsureSuccessStatusCode();
        }
        finally
        {
            Environment.SetEnvironmentVariable("NODE_ID", null);
        }
    }

    public async Task DisposeAsync()
    {
        if (_node1 is not null) await _node1.DisposeAsync();
        if (_node2 is not null) await _node2.DisposeAsync();
        Environment.SetEnvironmentVariable("POSTGRES_CONNECTION", null);
        Environment.SetEnvironmentVariable("REDIS_CONNECTION", null);
        Environment.SetEnvironmentVariable("ROUTING_MODE", null);
        Environment.SetEnvironmentVariable("OTEL_CONSOLE_EXPORTER", null);
        await Task.WhenAll(_postgres.DisposeAsync().AsTask(), _redis.DisposeAsync().AsTask());
    }

    private WebApplicationFactory<Program> CreateNodeFactory(string nodeId, string routingMode)
    {
        var pgConn = _postgres.GetConnectionString();
        var redisConn = _redis.GetConnectionString();

        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Node:NodeId"] = nodeId,
                    ["Routing:Mode"] = routingMode,
                    ["ConnectionStrings:Postgres"] = pgConn,
                    ["ConnectionStrings:Redis"] = redisConn,
                    ["Metrics:ConsoleExporter"] = "false",
                    ["PersistWriter:FlushIntervalMs"] = "20",
                    ["ChannelBatcher:FlushIntervalMs"] = "50"
                });
            });
        });
    }

    private static async Task<string> GetTokenAsync(HttpClient client, Guid userId)
    {
        var resp = await client.PostAsJsonAsync("/dev/token", new DevTokenRequest { UserId = userId });
        resp.EnsureSuccessStatusCode();
        var dto = await resp.Content.ReadFromJsonAsync<DevTokenResponse>();
        return dto!.AccessToken;
    }

    private static HubConnection BuildHubConnection(WebApplicationFactory<Program> node, string token)
    {
        return new HubConnectionBuilder()
            .WithUrl(new Uri(node.Server.BaseAddress, "/hubs/chat"), options =>
            {
                options.Transports = HttpTransportType.WebSockets;
                options.SkipNegotiation = true;
                options.AccessTokenProvider = () => Task.FromResult<string?>(token);
                options.WebSocketFactory = async (context, ct) =>
                {
                    var wsClient = node.Server.CreateWebSocketClient();
                    wsClient.ConfigureRequest = req =>
                    {
                        req.Headers.Authorization = $"Bearer {token}";
                    };
                    return await wsClient.ConnectAsync(context.Uri, ct);
                };
            })
            .AddMessagePackProtocol()
            .Build();
    }

    private async Task WaitForPresenceAsync(Guid userId, string expectedNodeId, TimeSpan timeout)
    {
        using var mux = await ConnectionMultiplexer.ConnectAsync(_redis.GetConnectionString());
        var db = mux.GetDatabase();
        var deadline = DateTime.UtcNow + timeout;

        string? lastVal = null;
        while (DateTime.UtcNow < deadline)
        {
            var val = await db.StringGetAsync($"presence:{userId:N}");
            lastVal = val.HasValue ? val.ToString() : "<null>";
            if (val == expectedNodeId)
            {
                return;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException($"Presence for {userId} on {expectedNodeId} was not set within {timeout} (last Redis value: {lastVal}).");
    }

    [Fact]
    public async Task CrossNodeDm_ChannelFanOut_Dedupe_SequencerColdStart_AndNodeDownReplay()
    {
        using var client1 = _node1.CreateClient();
        var seedResp = await client1.PostAsJsonAsync("/dev/seed", new SeedRequest
        {
            Users = 4,
            DmPairs = 1,
            ChannelPosters = 1,
            ChannelListeners = 2,
            Reset = false
        });
        seedResp.EnsureSuccessStatusCode();
        var seeded = (await seedResp.Content.ReadFromJsonAsync<SeedResponse>())!;

        var dmPair = seeded.DmPairs[0];
        var posterId = seeded.PosterIds[0];
        var listener1Id = seeded.ListenerIds[0];
        var listener2Id = seeded.ListenerIds[1];

        var tokenA = await GetTokenAsync(client1, dmPair.UserAId);
        var tokenB = await GetTokenAsync(client1, dmPair.UserBId);
        var tokenPoster = await GetTokenAsync(client1, posterId);
        var tokenL1 = await GetTokenAsync(client1, listener1Id);
        var tokenL2 = await GetTokenAsync(client1, listener2Id);

        // 1. Cross-node DM: UserA on node-1 -> UserB on node-2
        await using var connA = BuildHubConnection(_node1, tokenA);
        await using var connB = BuildHubConnection(_node2, tokenB);

        var receivedByB = new ConcurrentQueue<ChatMessageDto>();
        var dmArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connB.On<ChatMessageDto>(HubEvents.Message, msg =>
        {
            receivedByB.Enqueue(msg);
            dmArrived.TrySetResult();
        });

        await connA.StartAsync();
        await connB.StartAsync();
        await WaitForPresenceAsync(dmPair.UserBId, "node-2", TimeSpan.FromSeconds(5));

        var dedupeMsgId = Guid.NewGuid();
        var ack1 = await connA.InvokeAsync<AckDto>(HubMethods.SendDirect, dmPair.ConversationId, dedupeMsgId, "cross-node-hi");
        var ackDup = await connA.InvokeAsync<AckDto>(HubMethods.SendDirect, dmPair.ConversationId, dedupeMsgId, "cross-node-hi");

        Assert.Equal(1, ack1.Seq);
        Assert.Equal(ack1.Seq, ackDup.Seq);

        await dmArrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(150); // ensure duplicate was NOT delivered a second time
        Assert.Single(receivedByB);
        Assert.True(receivedByB.TryDequeue(out var deliveredDm));
        Assert.Equal("cross-node-hi", deliveredDm!.Body);

        // 2. Cross-node channel fan-out: Poster on node-1 -> Listener1 on node-1 and Listener2 on node-2
        await using var connPoster = BuildHubConnection(_node1, tokenPoster);
        await using var connL1 = BuildHubConnection(_node1, tokenL1);
        await using var connL2 = BuildHubConnection(_node2, tokenL2);

        var l1Got = new TaskCompletionSource<ChatMessageDto[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var l2Got = new TaskCompletionSource<ChatMessageDto[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        connL1.On<ChatMessageDto[]>(HubEvents.Messages, batch => l1Got.TrySetResult(batch));
        connL2.On<ChatMessageDto[]>(HubEvents.Messages, batch => l2Got.TrySetResult(batch));

        await connPoster.StartAsync();
        await connL1.StartAsync();
        await connL2.StartAsync();
        await WaitForPresenceAsync(listener1Id, "node-1", TimeSpan.FromSeconds(5));
        await WaitForPresenceAsync(listener2Id, "node-2", TimeSpan.FromSeconds(5));
        await Task.Delay(100);

        var chAck = await connPoster.InvokeAsync<AckDto>(HubMethods.SendToChannel, seeded.ChannelId, Guid.NewGuid(), "broadcast-hello");
        Assert.Equal(1, chAck.Seq);

        var batch1 = await l1Got.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var batch2 = await l2Got.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(batch1, m => m.Body == "broadcast-hello");
        Assert.Contains(batch2, m => m.Body == "broadcast-hello");

        // 3. Message sent while node-2 is down is recovered by UserB via REST replay on node-1
        await connB.StopAsync();
        await _node2.DisposeAsync();
        _node2 = null!;

        var offlineAck = await connA.InvokeAsync<AckDto>(HubMethods.SendDirect, dmPair.ConversationId, Guid.NewGuid(), "sent-while-node2-down");
        Assert.Equal(2, offlineAck.Seq);

        // Wait briefly for the 20ms Postgres batch writer to commit seq=1 and seq=2.
        await Task.Delay(250);

        using var replayReq = new HttpRequestMessage(
            HttpMethod.Get,
            $"/conversations/{dmPair.ConversationId}/messages?afterSeq=1&limit=10");
        replayReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenB);
        var replayResp = await client1.SendAsync(replayReq);
        replayResp.EnsureSuccessStatusCode();

        var missed = (await replayResp.Content.ReadFromJsonAsync<List<ChatMessageDto>>())!;
        Assert.Single(missed);
        Assert.Equal(2, missed[0].Seq);
        Assert.Equal("sent-while-node2-down", missed[0].Body);

        // 4. Sequencer cold-start seeding: delete Redis seq key, start a fresh node-3, verify next seq is 3 (never resets to 1)
        using (var mux = await ConnectionMultiplexer.ConnectAsync(_redis.GetConnectionString()))
        {
            await mux.GetDatabase().KeyDeleteAsync($"seq:{dmPair.ConversationId:N}");
        }

        await using var node3 = CreateNodeFactory("node-3", "Custom");
        try
        {
            Environment.SetEnvironmentVariable("NODE_ID", "node-3");
            using var c3 = node3.CreateClient();
            var h3 = await c3.GetAsync("/health/ready");
            h3.EnsureSuccessStatusCode();
        }
        finally
        {
            Environment.SetEnvironmentVariable("NODE_ID", null);
        }
        await using var connA3 = BuildHubConnection(node3, tokenA);
        await connA3.StartAsync();

        var afterColdStartAck = await connA3.InvokeAsync<AckDto>(HubMethods.SendDirect, dmPair.ConversationId, Guid.NewGuid(), "after-redis-flush");
        Assert.Equal(3, afterColdStartAck.Seq);
    }
}
