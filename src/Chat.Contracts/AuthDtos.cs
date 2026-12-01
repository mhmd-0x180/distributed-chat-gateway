namespace Chat.Contracts;

public sealed class DevTokenRequest
{
    public Guid? UserId { get; init; }
    public string? Name { get; init; }
}

public sealed class DevTokenResponse
{
    public Guid UserId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string AccessToken { get; init; } = string.Empty;
    public DateTime ExpiresAtUtc { get; init; }
}

public sealed class SeedRequest
{
    public int Users { get; init; } = 100;
    public int DmPairs { get; init; } = 50;
    public int ChannelListeners { get; init; } = 100;
    public int ChannelPosters { get; init; } = 5;
    public string ChannelName { get; init; } = "general";
    public bool Reset { get; init; }
}

public sealed class SeedDmPairDto
{
    public Guid ConversationId { get; init; }
    public Guid UserAId { get; init; }
    public Guid UserBId { get; init; }
}

public sealed class SeedResponse
{
    public Guid ChannelId { get; init; }
    public IReadOnlyList<Guid> PosterIds { get; init; } = Array.Empty<Guid>();
    public IReadOnlyList<Guid> ListenerIds { get; init; } = Array.Empty<Guid>();
    public IReadOnlyList<SeedDmPairDto> DmPairs { get; init; } = Array.Empty<SeedDmPairDto>();
    public long ElapsedMs { get; init; }
}
