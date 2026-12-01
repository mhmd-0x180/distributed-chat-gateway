namespace Chat.Core;

public sealed class RateLimitOptions
{
    public bool Enabled { get; init; } = true;
    public int UserMessagesPerSecond { get; init; } = 100;
    public int ChannelMessagesPerSecond { get; init; } = 200;
    public int ConnectPermitsPerSecond { get; init; } = 2000;
}
