using Chat.Contracts;

namespace Chat.Core.Interfaces;

public interface IChatSeeder
{
    Task<SeedResponse> SeedAsync(SeedRequest request, CancellationToken ct = default);
}
