using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using StackExchange.Redis;

namespace Chat.Api.Services;

/// <summary>
/// Readiness check verifying Redis and PostgreSQL connectivity when configured.
/// </summary>
public sealed class DependencyHealthCheck : IHealthCheck
{
    private readonly string? _postgresConnection;
    private readonly IConnectionMultiplexer? _redis;
    private readonly GracefulShutdownHostedService _shutdown;

    public DependencyHealthCheck(
        string? postgresConnection,
        IConnectionMultiplexer? redis,
        GracefulShutdownHostedService shutdown)
    {
        _postgresConnection = postgresConnection;
        _redis = redis;
        _shutdown = shutdown;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        if (_shutdown.IsShuttingDown)
        {
            return HealthCheckResult.Unhealthy("Node is draining.");
        }

        if (_redis is not null && !_redis.IsConnected)
        {
            return HealthCheckResult.Degraded("Redis is temporarily disconnected.");
        }

        if (!string.IsNullOrWhiteSpace(_postgresConnection))
        {
            try
            {
                await using var conn = new NpgsqlConnection(_postgresConnection);
                await conn.OpenAsync(cancellationToken);
                await using var cmd = new NpgsqlCommand("SELECT 1;", conn);
                await cmd.ExecuteScalarAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                return HealthCheckResult.Unhealthy("PostgreSQL unreachable.", ex);
            }
        }

        return HealthCheckResult.Healthy("Ready.");
    }
}
