namespace Chat.Core;

public sealed class JwtOptions
{
    public string Issuer { get; init; } = "chat-gateway-dev";
    public string Audience { get; init; } = "chat-clients";
    public string SigningKey { get; init; } = "dev-only-super-secret-signing-key-at-least-32-bytes-long";
    public int LifetimeMinutes { get; init; } = 1440;
}
