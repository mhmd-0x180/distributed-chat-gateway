using Chat.Contracts;
using Chat.Core;
using Chat.Core.Interfaces;
using Chat.Core.Services;
using Chat.Infrastructure.InMemory;
using Xunit;

namespace Chat.Core.Tests;

public sealed class ChannelAndRateLimitTests
{
    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private sealed class CapturingRouter : IMessageRouter
    {
        public List<(Guid ChannelId, ChatMessageDto[] Batch)> Batches { get; } = new();

        public ValueTask RouteDirectAsync(Guid recipientUserId, ChatMessageDto message, CancellationToken ct = default)
            => ValueTask.CompletedTask;

        public ValueTask RouteDeliveredAsync(Guid senderUserId, DeliveryReceiptDto receipt, CancellationToken ct = default)
            => ValueTask.CompletedTask;

        public ValueTask RouteChannelBatchAsync(Guid channelId, ChatMessageDto[] batch, CancellationToken ct = default)
        {
            Batches.Add((channelId, batch));
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task SendToChannel_ListenerCannotPost_PosterCan()
    {
        var channelId = Guid.NewGuid();
        var posterId = Guid.NewGuid();
        var listenerId = Guid.NewGuid();

        var membership = new InMemoryMembershipStore();
        membership.AddChannelMember(channelId, posterId, MemberRole.Poster);
        membership.AddChannelMember(channelId, listenerId, MemberRole.Listener);

        var router = new CapturingRouter();
        var batcher = new ChannelBatcher(router, new ChannelBatcherOptions { MaxBatchSize = 10 });
        var rateLimiter = new SendRateLimiter(new RateLimitOptions { Enabled = true, UserMessagesPerSecond = 10, ChannelMessagesPerSecond = 10 });
        var pipeline = new SendPipeline(membership, new InMemoryDedupeStore(), new InMemorySequencer(), new InMemoryMessageStore(), router, rateLimiter, batcher);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(async () =>
            await pipeline.SendToChannelAsync(channelId, listenerId, Guid.NewGuid(), "nope"));

        var ack = await pipeline.SendToChannelAsync(channelId, posterId, Guid.NewGuid(), "allowed");
        Assert.Equal(1, ack.Seq);

        var flushed = await batcher.FlushOnceAsync();
        Assert.Equal(1, flushed);
        Assert.Single(router.Batches);
        Assert.Single(router.Batches[0].Batch);
        Assert.Equal("allowed", router.Batches[0].Batch[0].Body);
    }

    [Fact]
    public async Task ChannelBatcher_SplitsByMaxBatchSize_AndRejectsWhenQueueFull()
    {
        var channelId = Guid.NewGuid();
        var router = new CapturingRouter();
        var batcher = new ChannelBatcher(router, new ChannelBatcherOptions
        {
            MaxBatchSize = 2,
            QueueCapacity = 3
        });

        Assert.True(batcher.TryEnqueue(new ChatMessageDto { ConversationId = channelId, Seq = 1, Body = "1" }));
        Assert.True(batcher.TryEnqueue(new ChatMessageDto { ConversationId = channelId, Seq = 2, Body = "2" }));
        Assert.True(batcher.TryEnqueue(new ChatMessageDto { ConversationId = channelId, Seq = 3, Body = "3" }));

        // 4th message exceeds bounded capacity of 3 -> backpressure signal.
        Assert.False(batcher.TryEnqueue(new ChatMessageDto { ConversationId = channelId, Seq = 4, Body = "4" }));
        Assert.Equal(3, batcher.QueueDepth);

        var flushed = await batcher.FlushOnceAsync();
        Assert.Equal(3, flushed);
        Assert.Equal(0, batcher.QueueDepth);
        Assert.Equal(2, router.Batches.Count);
        Assert.Equal(2, router.Batches[0].Batch.Length);
        Assert.Single(router.Batches[1].Batch);
    }

    [Fact]
    public async Task ChannelBatcher_RunAsync_FlushesOnPeriodicTimer()
    {
        var channelId = Guid.NewGuid();
        var router = new CapturingRouter();
        var batcher = new ChannelBatcher(router, new ChannelBatcherOptions { FlushIntervalMs = 50, MaxBatchSize = 10 });

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
        var loop = batcher.RunAsync(cts.Token);

        batcher.TryEnqueue(new ChatMessageDto { ConversationId = channelId, Seq = 1, Body = "timed" });
        await loop;

        Assert.Single(router.Batches);
        Assert.Equal(1, router.Batches[0].Batch[0].Seq);
    }

    [Fact]
    public void SendRateLimiter_EnforcesPerUserAndPerChannelLimits_AndResetsNextSecond()
    {
        var clock = new ManualTimeProvider();
        var limiter = new SendRateLimiter(new RateLimitOptions
        {
            Enabled = true,
            UserMessagesPerSecond = 2,
            ChannelMessagesPerSecond = 3
        }, clock);

        var user1 = Guid.NewGuid();
        var user2 = Guid.NewGuid();
        var channel = Guid.NewGuid();

        Assert.True(limiter.TryAcquireUser(user1));
        Assert.True(limiter.TryAcquireUser(user1));
        Assert.False(limiter.TryAcquireUser(user1));

        Assert.True(limiter.TryAcquireChannel(channel));
        Assert.True(limiter.TryAcquireChannel(channel));
        Assert.True(limiter.TryAcquireChannel(channel));
        Assert.False(limiter.TryAcquireChannel(channel));

        // Different user still has its own quota.
        Assert.True(limiter.TryAcquireUser(user2));

        // Advancing 1 second resets both windows.
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(limiter.TryAcquireUser(user1));
        Assert.True(limiter.TryAcquireChannel(channel));
    }
}
