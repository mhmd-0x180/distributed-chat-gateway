using System.Diagnostics;
using Chat.Contracts;
using Chat.Core.Interfaces;
using Chat.Infrastructure.InMemory;
using Npgsql;
using NpgsqlTypes;

namespace Chat.Infrastructure.Persistence;

/// <summary>
/// Bulk-seeds users, DM pairs, and channel memberships using Npgsql binary COPY
/// so seeding 30K+ users for load tests completes in seconds instead of minutes.
/// </summary>
public sealed class PostgresSeeder : IChatSeeder
{
    private readonly string _connectionString;
    private readonly IMembershipCacheInvalidator _cacheInvalidator;

    public PostgresSeeder(string connectionString, IMembershipCacheInvalidator cacheInvalidator)
    {
        _connectionString = connectionString;
        _cacheInvalidator = cacheInvalidator;
    }

    public async Task EnsureDemoDataAsync(CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        const string sql = """
            INSERT INTO users (id, name, created_at)
            VALUES (@aliceId, 'Alice', NOW()), (@bobId, 'Bob', NOW())
            ON CONFLICT (id) DO NOTHING;

            INSERT INTO conversations (id, type, name, created_at)
            VALUES (@convId, 'dm', 'Alice-Bob Demo', NOW())
            ON CONFLICT (id) DO NOTHING;

            INSERT INTO members (conversation_id, user_id, role)
            VALUES (@convId, @aliceId, 'member'), (@convId, @bobId, 'member')
            ON CONFLICT (conversation_id, user_id) DO NOTHING;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("aliceId", InMemoryMembershipStore.AliceId);
        cmd.Parameters.AddWithValue("bobId", InMemoryMembershipStore.BobId);
        cmd.Parameters.AddWithValue("convId", InMemoryMembershipStore.DemoDmConversationId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<SeedResponse> SeedAsync(SeedRequest request, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var userCount = Math.Max(request.Users, Math.Max(request.DmPairs * 2, request.ChannelListeners + request.ChannelPosters));
        var dmPairsCount = Math.Max(0, request.DmPairs);
        var posterCount = Math.Max(0, request.ChannelPosters);
        var listenerCount = Math.Max(0, request.ChannelListeners);
        var runTag = Guid.NewGuid().ToString("N")[..8];
        var now = DateTime.UtcNow;

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        if (request.Reset)
        {
            await using var truncate = new NpgsqlCommand("TRUNCATE TABLE messages, members, conversations, users;", conn);
            await truncate.ExecuteNonQueryAsync(ct);
            await EnsureDemoDataAsync(ct);
        }

        var userIds = new Guid[userCount];
        for (var i = 0; i < userCount; i++)
        {
            userIds[i] = Guid.NewGuid();
        }

        // 1. Bulk copy users
        await using (var userWriter = await conn.BeginBinaryImportAsync(
            "COPY users (id, name, created_at) FROM STDIN (FORMAT BINARY)", ct))
        {
            for (var i = 0; i < userCount; i++)
            {
                await userWriter.StartRowAsync(ct);
                await userWriter.WriteAsync(userIds[i], NpgsqlDbType.Uuid, ct);
                await userWriter.WriteAsync($"u_{runTag}_{i}", NpgsqlDbType.Text, ct);
                await userWriter.WriteAsync(now, NpgsqlDbType.TimestampTz, ct);
            }

            await userWriter.CompleteAsync(ct);
        }

        // 2. Bulk copy conversations (DM pairs + 1 broadcast channel)
        var channelId = Guid.NewGuid();
        var dmPairs = new List<SeedDmPairDto>(dmPairsCount);

        await using (var convWriter = await conn.BeginBinaryImportAsync(
            "COPY conversations (id, type, name, created_at) FROM STDIN (FORMAT BINARY)", ct))
        {
            await convWriter.StartRowAsync(ct);
            await convWriter.WriteAsync(channelId, NpgsqlDbType.Uuid, ct);
            await convWriter.WriteAsync(ConversationTypes.Channel, NpgsqlDbType.Text, ct);
            await convWriter.WriteAsync($"{request.ChannelName}-{runTag}", NpgsqlDbType.Text, ct);
            await convWriter.WriteAsync(now, NpgsqlDbType.TimestampTz, ct);

            for (var i = 0; i < dmPairsCount; i++)
            {
                var convId = Guid.NewGuid();
                var userA = userIds[i * 2];
                var userB = userIds[i * 2 + 1];
                dmPairs.Add(new SeedDmPairDto { ConversationId = convId, UserAId = userA, UserBId = userB });

                await convWriter.StartRowAsync(ct);
                await convWriter.WriteAsync(convId, NpgsqlDbType.Uuid, ct);
                await convWriter.WriteAsync(ConversationTypes.Direct, NpgsqlDbType.Text, ct);
                await convWriter.WriteNullAsync(ct);
                await convWriter.WriteAsync(now, NpgsqlDbType.TimestampTz, ct);
            }

            await convWriter.CompleteAsync(ct);
        }

        // 3. Bulk copy memberships (DM members + channel posters + channel listeners)
        var posterIds = new List<Guid>(posterCount);
        var listenerIds = new List<Guid>(listenerCount);

        await using (var memberWriter = await conn.BeginBinaryImportAsync(
            "COPY members (conversation_id, user_id, role) FROM STDIN (FORMAT BINARY)", ct))
        {
            foreach (var pair in dmPairs)
            {
                await memberWriter.StartRowAsync(ct);
                await memberWriter.WriteAsync(pair.ConversationId, NpgsqlDbType.Uuid, ct);
                await memberWriter.WriteAsync(pair.UserAId, NpgsqlDbType.Uuid, ct);
                await memberWriter.WriteAsync("member", NpgsqlDbType.Text, ct);

                await memberWriter.StartRowAsync(ct);
                await memberWriter.WriteAsync(pair.ConversationId, NpgsqlDbType.Uuid, ct);
                await memberWriter.WriteAsync(pair.UserBId, NpgsqlDbType.Uuid, ct);
                await memberWriter.WriteAsync("member", NpgsqlDbType.Text, ct);
            }

            for (var i = 0; i < posterCount; i++)
            {
                var posterId = userIds[i];
                posterIds.Add(posterId);

                await memberWriter.StartRowAsync(ct);
                await memberWriter.WriteAsync(channelId, NpgsqlDbType.Uuid, ct);
                await memberWriter.WriteAsync(posterId, NpgsqlDbType.Uuid, ct);
                await memberWriter.WriteAsync("poster", NpgsqlDbType.Text, ct);
            }

            for (var i = 0; i < listenerCount; i++)
            {
                var listenerId = userIds[posterCount + i];
                listenerIds.Add(listenerId);

                await memberWriter.StartRowAsync(ct);
                await memberWriter.WriteAsync(channelId, NpgsqlDbType.Uuid, ct);
                await memberWriter.WriteAsync(listenerId, NpgsqlDbType.Uuid, ct);
                await memberWriter.WriteAsync("listener", NpgsqlDbType.Text, ct);
            }

            await memberWriter.CompleteAsync(ct);
        }

        _cacheInvalidator.InvalidateAll();
        sw.Stop();

        return new SeedResponse
        {
            ChannelId = channelId,
            PosterIds = posterIds,
            ListenerIds = listenerIds,
            DmPairs = dmPairs,
            ElapsedMs = sw.ElapsedMilliseconds
        };
    }
}
