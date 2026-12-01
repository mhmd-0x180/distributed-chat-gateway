using Chat.Infrastructure.Persistence;

namespace Chat.Api.Services;

/// <summary>
/// Runs the PostgresMessageStore background batch writer and drains queued messages on SIGTERM.
/// </summary>
public sealed class PostgresPersistHostedService : BackgroundService
{
    private readonly PostgresMessageStore _store;

    public PostgresPersistHostedService(PostgresMessageStore store)
    {
        _store = store;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        return _store.RunWriterAsync(stoppingToken);
    }
}
