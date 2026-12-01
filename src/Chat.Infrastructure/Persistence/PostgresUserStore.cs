using Chat.Core.Interfaces;
using Chat.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace Chat.Infrastructure.Persistence;

public sealed class PostgresUserStore : IUserStore
{
    private readonly IDbContextFactory<ChatDbContext> _dbFactory;

    public PostgresUserStore(IDbContextFactory<ChatDbContext> dbFactory)
    {
        _dbFactory = dbFactory;
    }

    public async Task<(Guid UserId, string Name)> EnsureUserAsync(Guid? userId, string? name, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        if (userId is { } id && id != Guid.Empty)
        {
            var existingById = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct);
            if (existingById is not null)
            {
                return (existingById.Id, existingById.Name);
            }
        }

        if (!string.IsNullOrWhiteSpace(name))
        {
            var trimmed = name.Trim();
            var existingByName = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Name == trimmed, ct);
            if (existingByName is not null)
            {
                return (existingByName.Id, existingByName.Name);
            }
        }

        var newId = userId is { } provided && provided != Guid.Empty ? provided : Guid.NewGuid();
        var finalName = string.IsNullOrWhiteSpace(name) ? $"user-{newId:N}"[..16] : name.Trim();

        db.Users.Add(new UserEntity
        {
            Id = newId,
            Name = finalName,
            CreatedAt = DateTime.UtcNow
        });

        await db.SaveChangesAsync(ct);
        return (newId, finalName);
    }
}
