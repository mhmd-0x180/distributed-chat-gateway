namespace Chat.Core;

public sealed class MembershipCacheOptions
{
    /// <summary>
    /// Short per-node TTL keeps hot-path membership checks off PostgreSQL while bounding staleness.
    /// </summary>
    public int TtlSeconds { get; init; } = 30;

    /// <summary>
    /// Caps cached entries so memory remains bounded under high user/conversation counts.
    /// </summary>
    public long SizeLimit { get; init; } = 200_000;
}
