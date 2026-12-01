using System.Collections.Concurrent;
using Chat.Core.Interfaces;

namespace Chat.Infrastructure.InMemory;

public sealed class InMemoryUserStore : IUserStore
{
    private readonly ConcurrentDictionary<Guid, string> _users = new();

    public InMemoryUserStore()
    {
        _users[InMemoryMembershipStore.AliceId] = "Alice";
        _users[InMemoryMembershipStore.BobId] = "Bob";
    }

    public Task<(Guid UserId, string Name)> EnsureUserAsync(Guid? userId, string? name, CancellationToken ct = default)
    {
        var id = userId is { } provided && provided != Guid.Empty ? provided : Guid.NewGuid();
        var resolvedName = string.IsNullOrWhiteSpace(name) ? $"user-{id:N}"[..16] : name.Trim();

        var storedName = _users.GetOrAdd(id, resolvedName);
        return Task.FromResult((id, storedName));
    }
}
