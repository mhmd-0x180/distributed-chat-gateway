using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;
using Chat.Api.Auth;
using Chat.Api.Delivery;
using Chat.Api.Hubs;
using Chat.Api.Services;
using Chat.Contracts;
using Chat.Core;
using Chat.Core.Interfaces;
using Chat.Core.Services;
using Chat.Infrastructure.InMemory;
using Chat.Infrastructure.Persistence;
using Chat.Infrastructure.Redis;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

// Pre-size ThreadPool to prevent ramp-up starvation during 10K-connection ramps and reconnect storms.
ThreadPool.SetMinThreads(workerThreads: Math.Max(64, Environment.ProcessorCount * 8), completionPortThreads: 64);

// Remove default upgraded-connection limits so a single gateway node can hold 10K+ concurrent WebSockets.
builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.Limits.MaxConcurrentConnections = null;
    kestrel.Limits.MaxConcurrentUpgradedConnections = null;
});

builder.Services.Configure<HostOptions>(options =>
{
    options.ShutdownTimeout = TimeSpan.FromSeconds(30);
});

var nodeOptions = new NodeOptions
{
    NodeId = Environment.GetEnvironmentVariable("NODE_ID")
             ?? builder.Configuration["Node:NodeId"]
             ?? "node-1",
    RoutingMode = Environment.GetEnvironmentVariable("ROUTING_MODE")
                  ?? builder.Configuration["Routing:Mode"]
                  ?? builder.Configuration["Node:RoutingMode"]
                  ?? "Custom"
};

var useStockBackplane = string.Equals(nodeOptions.RoutingMode, "StockBackplane", StringComparison.OrdinalIgnoreCase);

var jwtOptions = new JwtOptions
{
    Issuer = builder.Configuration["Jwt:Issuer"] ?? "chat-gateway-dev",
    Audience = builder.Configuration["Jwt:Audience"] ?? "chat-clients",
    SigningKey = Environment.GetEnvironmentVariable("JWT_SIGNING_KEY")
                 ?? builder.Configuration["Jwt:SigningKey"]
                 ?? "dev-only-super-secret-signing-key-at-least-32-bytes-long",
    LifetimeMinutes = builder.Configuration.GetValue("Jwt:LifetimeMinutes", 1440)
};

var cacheOptions = new MembershipCacheOptions
{
    TtlSeconds = builder.Configuration.GetValue("MembershipCache:TtlSeconds", 30),
    SizeLimit = builder.Configuration.GetValue<long>("MembershipCache:SizeLimit", 200_000)
};

var batcherOptions = new ChannelBatcherOptions
{
    FlushIntervalMs = builder.Configuration.GetValue("ChannelBatcher:FlushIntervalMs", 100),
    MaxBatchSize = builder.Configuration.GetValue("ChannelBatcher:MaxBatchSize", 128),
    QueueCapacity = builder.Configuration.GetValue("ChannelBatcher:QueueCapacity", 8192)
};

var persistOptions = new PersistWriterOptions
{
    FlushIntervalMs = builder.Configuration.GetValue("PersistWriter:FlushIntervalMs", 30),
    MaxBatchSize = builder.Configuration.GetValue("PersistWriter:MaxBatchSize", 500),
    QueueCapacity = builder.Configuration.GetValue("PersistWriter:QueueCapacity", 16384)
};

var rateLimitOptions = new RateLimitOptions
{
    Enabled = builder.Configuration.GetValue("RateLimiting:Enabled", true),
    UserMessagesPerSecond = builder.Configuration.GetValue("RateLimiting:UserMessagesPerSecond", 100),
    ChannelMessagesPerSecond = builder.Configuration.GetValue("RateLimiting:ChannelMessagesPerSecond", 200),
    ConnectPermitsPerSecond = builder.Configuration.GetValue("RateLimiting:ConnectPermitsPerSecond", 2000)
};

var transportMaxBufferBytes = builder.Configuration.GetValue<long>("SlowConsumer:TransportMaxBufferSizeBytes", 32 * 1024);
var appMaxBufferBytes = builder.Configuration.GetValue<long>("SlowConsumer:ApplicationMaxBufferSizeBytes", 32 * 1024);
var transportSendTimeoutSec = builder.Configuration.GetValue("SlowConsumer:TransportSendTimeoutSeconds", 5);

var postgresConnection = Environment.GetEnvironmentVariable("POSTGRES_CONNECTION")
                         ?? builder.Configuration.GetConnectionString("Postgres");
var redisConnection = Environment.GetEnvironmentVariable("REDIS_CONNECTION")
                      ?? builder.Configuration.GetConnectionString("Redis");
var enableOtelConsole = string.Equals(
    Environment.GetEnvironmentVariable("OTEL_CONSOLE_EXPORTER") ?? builder.Configuration["Metrics:ConsoleExporter"],
    "true",
    StringComparison.OrdinalIgnoreCase);

builder.Services.AddSingleton(nodeOptions);
builder.Services.AddSingleton(jwtOptions);
builder.Services.AddSingleton(cacheOptions);
builder.Services.AddSingleton(batcherOptions);
builder.Services.AddSingleton(persistOptions);
builder.Services.AddSingleton(rateLimitOptions);
builder.Services.AddSingleton<JwtTokenService>();
builder.Services.AddSingleton<LocalConnectionTracker>();
builder.Services.AddSingleton(_ => new ChatMetrics(nodeOptions.NodeId));

// OpenTelemetry metrics: exports custom Chat.Gateway meter + .NET System.Runtime GC/memory metrics.
builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService("chat-gateway", serviceInstanceId: nodeOptions.NodeId))
    .WithMetrics(metrics =>
    {
        metrics.AddMeter(ChatMetrics.MeterName);
        metrics.AddMeter("System.Runtime");
        if (enableOtelConsole)
        {
            metrics.AddConsoleExporter((_, readerOptions) =>
            {
                readerOptions.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = 10_000;
            });
        }
    });

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtOptions.Issuer,
            ValidateAudience = true,
            ValidAudience = jwtOptions.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.SigningKey)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30)
        };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"];
                var path = context.HttpContext.Request.Path;
                if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs/chat"))
                {
                    context.Token = accessToken;
                }

                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorization();

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddFixedWindowLimiter("connect", limiter =>
    {
        limiter.PermitLimit = Math.Max(1, rateLimitOptions.ConnectPermitsPerSecond);
        limiter.Window = TimeSpan.FromSeconds(1);
        limiter.QueueLimit = 0;
    });
});

builder.Services.AddSingleton<ILocalDelivery, SignalRLocalDelivery>();
builder.Services.AddSingleton<SendRateLimiter>();
builder.Services.AddSingleton<ChannelBatcher>(sp =>
    new ChannelBatcher(
        sp.GetRequiredService<IMessageRouter>(),
        sp.GetRequiredService<ChannelBatcherOptions>(),
        TimeProvider.System,
        sp.GetRequiredService<ChatMetrics>()));
builder.Services.AddSingleton<SendPipeline>();

// Hosted service shutdown runs in REVERSE registration order:
// 1. PostgresPersistHostedService stops LAST so it drains all messages flushed earlier.
if (!string.IsNullOrWhiteSpace(postgresConnection))
{
    builder.Services.AddPooledDbContextFactory<ChatDbContext>(options =>
        options.UseNpgsql(postgresConnection));

    builder.Services.AddSingleton<PostgresMessageStore>(sp =>
        new PostgresMessageStore(
            postgresConnection,
            sp.GetRequiredService<PersistWriterOptions>(),
            sp.GetRequiredService<ILogger<PostgresMessageStore>>()));
    builder.Services.AddSingleton<IMessageStore>(sp => sp.GetRequiredService<PostgresMessageStore>());
    builder.Services.AddSingleton<IPersistMetrics>(sp => sp.GetRequiredService<PostgresMessageStore>());
    builder.Services.AddHostedService<PostgresPersistHostedService>();

    builder.Services.AddSingleton<IUserStore, PostgresUserStore>();
    builder.Services.AddSingleton<ISeqSeedSource, PostgresSeqSeedSource>();
    builder.Services.AddSingleton<PostgresMembershipStore>();
    builder.Services.AddSingleton<CachedMembershipStore>(sp =>
        new CachedMembershipStore(sp.GetRequiredService<PostgresMembershipStore>(), sp.GetRequiredService<MembershipCacheOptions>()));
    builder.Services.AddSingleton<IMembershipStore>(sp => sp.GetRequiredService<CachedMembershipStore>());
    builder.Services.AddSingleton<IMembershipCacheInvalidator>(sp => sp.GetRequiredService<CachedMembershipStore>());
    builder.Services.AddSingleton<PostgresSeeder>(sp =>
        new PostgresSeeder(postgresConnection, sp.GetRequiredService<IMembershipCacheInvalidator>()));
    builder.Services.AddSingleton<IChatSeeder>(sp => sp.GetRequiredService<PostgresSeeder>());
}
else
{
    builder.Services.AddSingleton<InMemoryMessageStore>();
    builder.Services.AddSingleton<IMessageStore>(sp => sp.GetRequiredService<InMemoryMessageStore>());
    builder.Services.AddSingleton<IPersistMetrics>(sp => sp.GetRequiredService<InMemoryMessageStore>());

    builder.Services.AddSingleton<InMemoryUserStore>();
    builder.Services.AddSingleton<IUserStore>(sp => sp.GetRequiredService<InMemoryUserStore>());
    builder.Services.AddSingleton<ISeqSeedSource, InMemorySeqSeedSource>();
    builder.Services.AddSingleton<InMemoryMembershipStore>();
    builder.Services.AddSingleton<CachedMembershipStore>(sp =>
        new CachedMembershipStore(sp.GetRequiredService<InMemoryMembershipStore>(), sp.GetRequiredService<MembershipCacheOptions>()));
    builder.Services.AddSingleton<IMembershipStore>(sp => sp.GetRequiredService<CachedMembershipStore>());
    builder.Services.AddSingleton<IMembershipCacheInvalidator>(sp => sp.GetRequiredService<CachedMembershipStore>());
    builder.Services.AddSingleton<IChatSeeder, InMemorySeeder>();
}

if (!string.IsNullOrWhiteSpace(redisConnection))
{
    var redisConfig = ConfigurationOptions.Parse(redisConnection);
    redisConfig.AbortOnConnectFail = false;

    builder.Services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(redisConfig));
    builder.Services.AddSingleton<IPresenceStore, RedisPresenceStore>();
    builder.Services.AddSingleton<ISequencer, RedisSequencer>();
    builder.Services.AddSingleton<IDedupeStore, RedisDedupeStore>();

    if (useStockBackplane)
    {
        // Benchmark baseline: let SignalR's stock StackExchangeRedis backplane broadcast across nodes.
        builder.Services.AddSingleton<IMessageRouter, StockBackplaneMessageRouter>();
    }
    else
    {
        builder.Services.AddSingleton<IMessageRouter, RedisMessageRouter>();
        builder.Services.AddHostedService<RedisSubscriberHostedService>();
    }
}
else
{
    builder.Services.AddSingleton<IPresenceStore, InMemoryPresenceStore>();
    builder.Services.AddSingleton<ISequencer, InMemorySequencer>();
    builder.Services.AddSingleton<IDedupeStore, InMemoryDedupeStore>();
    builder.Services.AddSingleton<IMessageRouter, InMemoryMessageRouter>();
}

builder.Services.AddHostedService<ChannelBatcherHostedService>();
builder.Services.AddHostedService<PresenceHeartbeatHostedService>();

builder.Services.AddSingleton<GracefulShutdownHostedService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<GracefulShutdownHostedService>());

builder.Services.AddSingleton(sp => new DependencyHealthCheck(
    postgresConnection,
    sp.GetService<IConnectionMultiplexer>(),
    sp.GetRequiredService<GracefulShutdownHostedService>()));
builder.Services.AddHealthChecks()
    .AddCheck<DependencyHealthCheck>("dependencies");

builder.Services.AddSingleton<IUserIdProvider, SubClaimUserIdProvider>();

var signalRBuilder = builder.Services
    .AddSignalR(options =>
    {
        options.MaximumReceiveMessageSize = 16 * 1024;
        options.KeepAliveInterval = TimeSpan.FromSeconds(15);
        options.ClientTimeoutInterval = TimeSpan.FromSeconds(30);
    })
    .AddMessagePackProtocol();

if (useStockBackplane && !string.IsNullOrWhiteSpace(redisConnection))
{
    signalRBuilder.AddStackExchangeRedis(redisConnection, options =>
    {
        options.Configuration.AbortOnConnectFail = false;
        options.Configuration.ChannelPrefix = RedisChannel.Literal("chat-stock");
    });
}

var app = builder.Build();

// Bind observable gauges once DI container is built.
var chatMetrics = app.Services.GetRequiredService<ChatMetrics>();
var connTracker = app.Services.GetRequiredService<LocalConnectionTracker>();
var persistMetricsService = app.Services.GetRequiredService<IPersistMetrics>();
chatMetrics.BindGauges(
    () => connTracker.ActiveConnections,
    () => persistMetricsService.QueueDepth,
    () => persistMetricsService.LastWriteLagMs);

if (!string.IsNullOrWhiteSpace(postgresConnection))
{
    var dbFactory = app.Services.GetRequiredService<IDbContextFactory<ChatDbContext>>();
    await using var db = await dbFactory.CreateDbContextAsync();
    await db.Database.OpenConnectionAsync();
    try
    {
        // Serialize EF Core migrations across concurrent node startups on a fresh database.
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_lock(8421001);");
        await db.Database.MigrateAsync();
    }
    finally
    {
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock(8421001);");
    }

    if (app.Environment.IsDevelopment())
    {
        var seeder = app.Services.GetRequiredService<PostgresSeeder>();
        await seeder.EnsureDemoDataAsync();
    }
}

// Attach nodeId to every HTTP/WebSocket structured log scope.
app.Use(async (context, next) =>
{
    var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Request");
    using (logger.BeginScope(new Dictionary<string, object> { ["NodeId"] = nodeOptions.NodeId }))
    {
        await next();
    }
});

app.UseDefaultFiles();
app.UseStaticFiles();

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapHealthChecks("/health/ready");

app.MapGet("/health", (
    NodeOptions opts,
    ChannelBatcher batcher,
    LocalConnectionTracker connections,
    IPersistMetrics persistMetrics,
    GracefulShutdownHostedService shutdown,
    IServiceProvider sp) =>
{
    var redis = sp.GetService<IConnectionMultiplexer>();
    return Results.Ok(new
    {
        status = shutdown.IsShuttingDown ? "draining" : "ok",
        nodeId = opts.NodeId,
        routingMode = opts.RoutingMode,
        postgresConfigured = !string.IsNullOrWhiteSpace(postgresConnection),
        redisConfigured = redis is not null,
        redisConnected = redis?.IsConnected ?? false,
        activeConnections = connections.ActiveConnections,
        batcherQueueDepth = batcher.QueueDepth,
        persistQueueDepth = persistMetrics.QueueDepth,
        persistWriteLagMs = Math.Round(persistMetrics.LastWriteLagMs, 2),
        totalPersisted = persistMetrics.TotalPersisted,
        persistFlushErrors = persistMetrics.TotalFlushErrors,
        workingSetMb = Math.Round(Environment.WorkingSet / (1024.0 * 1024.0), 2),
        gcPauseMsTotal = Math.Round(GC.GetTotalPauseDuration().TotalMilliseconds, 2)
    });
});

var enableDevEndpoints = app.Environment.IsDevelopment()
                         || string.Equals(Environment.GetEnvironmentVariable("ENABLE_DEV_ENDPOINTS"), "true", StringComparison.OrdinalIgnoreCase);

if (enableDevEndpoints)
{
    app.MapPost("/dev/token", async (
        DevTokenRequest request,
        IUserStore userStore,
        JwtTokenService tokenService,
        CancellationToken ct) =>
    {
        var (userId, name) = await userStore.EnsureUserAsync(request.UserId, request.Name, ct);
        var (token, expiresAtUtc) = tokenService.IssueToken(userId, name);
        return Results.Ok(new DevTokenResponse
        {
            UserId = userId,
            Name = name,
            AccessToken = token,
            ExpiresAtUtc = expiresAtUtc
        });
    });

    app.MapPost("/dev/seed", async (
        SeedRequest request,
        IServiceProvider sp,
        CancellationToken ct) =>
    {
        var seeder = sp.GetService<IChatSeeder>();
        if (seeder is null)
        {
            return Results.Problem(
                title: "Seeder unavailable.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var result = await seeder.SeedAsync(request, ct);
        return Results.Ok(result);
    });
}

app.MapGet("/conversations/{id:guid}/messages", async (
    Guid id,
    long afterSeq,
    int? limit,
    ClaimsPrincipal user,
    IMembershipStore membership,
    IMessageStore store,
    CancellationToken ct) =>
{
    var rawUserId = user.FindFirst(ClaimTypes.NameIdentifier)?.Value
                    ?? user.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
    if (!Guid.TryParse(rawUserId, out var userId))
    {
        return Results.Unauthorized();
    }

    var role = await membership.GetRoleAsync(id, userId, ct);
    if (role is null)
    {
        return Results.Forbid();
    }

    var convType = await membership.GetConversationTypeAsync(id, ct);
    var capToLatest = string.Equals(convType, ConversationTypes.Channel, StringComparison.Ordinal);

    var cappedLimit = Math.Clamp(limit ?? 100, 1, 100);
    var messages = await store.GetAfterSeqAsync(id, afterSeq, cappedLimit, capToLatest, ct);
    return Results.Ok(messages);
}).RequireAuthorization();

app.MapHub<ChatHub>("/hubs/chat", options =>
{
    options.Transports = HttpTransportType.WebSockets;
    options.TransportMaxBufferSize = transportMaxBufferBytes;
    options.ApplicationMaxBufferSize = appMaxBufferBytes;
    options.TransportSendTimeout = TimeSpan.FromSeconds(Math.Max(1, transportSendTimeoutSec));
}).RequireRateLimiting("connect");

app.Run();

public partial class Program { }
