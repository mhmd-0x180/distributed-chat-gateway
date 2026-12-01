using Chat.Core;
using Chat.Core.Interfaces;
using Chat.Core.Services;

namespace Chat.Api.Services;

/// <summary>
/// Registered LAST so it stops FIRST on SIGTERM:
/// marks the node as draining (rejects new connections) and removes all local users' presence in Redis
/// before ChannelBatcher and PostgresPersistHostedService drain their queues.
/// </summary>
public sealed class GracefulShutdownHostedService : IHostedService
{
    private readonly LocalConnectionTracker _connections;
    private readonly IPresenceStore _presence;
    private readonly NodeOptions _nodeOptions;
    private readonly ILogger<GracefulShutdownHostedService> _logger;
    private volatile bool _isShuttingDown;

    public bool IsShuttingDown => _isShuttingDown;

    public GracefulShutdownHostedService(
        LocalConnectionTracker connections,
        IPresenceStore presence,
        NodeOptions nodeOptions,
        ILogger<GracefulShutdownHostedService> logger)
    {
        _connections = connections;
        _presence = presence;
        _nodeOptions = nodeOptions;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _isShuttingDown = true;
        var activeUsers = _connections.SnapshotActiveUsers();
        _logger.LogInformation("[{NodeId}] Graceful shutdown started: removing presence for {Count} active users.",
            _nodeOptions.NodeId, activeUsers.Count);

        if (activeUsers.Count > 0)
        {
            try
            {
                await _presence.RemoveBatchAsync(activeUsers, _nodeOptions.NodeId, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[{NodeId}] Presence cleanup during shutdown failed; keys will expire via TTL.",
                    _nodeOptions.NodeId);
            }
        }
    }
}
