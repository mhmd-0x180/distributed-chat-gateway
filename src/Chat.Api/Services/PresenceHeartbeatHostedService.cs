using Chat.Core;
using Chat.Core.Interfaces;
using Chat.Core.Services;

namespace Chat.Api.Services;

/// <summary>
/// Refreshes Redis presence TTLs every 10s in pipelined batches for all users connected to this node.
/// If Redis is briefly unavailable, logs and keeps local connections alive until Redis recovers.
/// </summary>
public sealed class PresenceHeartbeatHostedService : BackgroundService
{
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(10);

    private readonly LocalConnectionTracker _tracker;
    private readonly IPresenceStore _presence;
    private readonly NodeOptions _nodeOptions;
    private readonly ILogger<PresenceHeartbeatHostedService> _logger;

    public PresenceHeartbeatHostedService(
        LocalConnectionTracker tracker,
        IPresenceStore presence,
        NodeOptions nodeOptions,
        ILogger<PresenceHeartbeatHostedService> logger)
    {
        _tracker = tracker;
        _presence = presence;
        _nodeOptions = nodeOptions;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(HeartbeatInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                var users = _tracker.SnapshotActiveUsers();
                if (users.Count == 0)
                {
                    continue;
                }

                try
                {
                    await _presence.RefreshBatchAsync(users, _nodeOptions.NodeId, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[{NodeId}] Presence heartbeat failed for {Count} users; will retry next tick.",
                        _nodeOptions.NodeId, users.Count);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }
}
