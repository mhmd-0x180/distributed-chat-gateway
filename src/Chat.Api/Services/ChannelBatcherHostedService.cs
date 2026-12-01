using Chat.Core.Services;

namespace Chat.Api.Services;

/// <summary>
/// Hosts the Core ChannelBatcher loop inside ASP.NET Core without leaking BackgroundService into Chat.Core.
/// </summary>
public sealed class ChannelBatcherHostedService : BackgroundService
{
    private readonly ChannelBatcher _batcher;

    public ChannelBatcherHostedService(ChannelBatcher batcher)
    {
        _batcher = batcher;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        return _batcher.RunAsync(stoppingToken);
    }
}
