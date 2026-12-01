namespace Chat.Core.Interfaces;

public interface IUserStore
{
    Task<(Guid UserId, string Name)> EnsureUserAsync(Guid? userId, string? name, CancellationToken ct = default);
}
