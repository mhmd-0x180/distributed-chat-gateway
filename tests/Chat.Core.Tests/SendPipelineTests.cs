using Chat.Contracts;
using Chat.Core;
using Chat.Core.Interfaces;
using Chat.Core.Services;
using Chat.Infrastructure.InMemory;
using Xunit;

namespace Chat.Core.Tests;

public sealed class SendPipelineTests
{
    private sealed class RecordingLocalDelivery : ILocalDelivery
    {
        public List<(Guid UserId, ChatMessageDto Message)> DirectMessages { get; } = new();
        public List<(Guid UserId, DeliveryReceiptDto Receipt)> Receipts { get; } = new();
        public List<(Guid ChannelId, ChatMessageDto[] Batch)> ChannelBatches { get; } = new();

        public ValueTask SendDirectToUserAsync(Guid userId, ChatMessageDto message, CancellationToken ct = default)
        {
            DirectMessages.Add((userId, message));
            return ValueTask.CompletedTask;
        }

        public ValueTask SendDeliveredToUserAsync(Guid userId, DeliveryReceiptDto receipt, CancellationToken ct = default)
        {
            Receipts.Add((userId, receipt));
            return ValueTask.CompletedTask;
        }

        public ValueTask SendBatchToChannelAsync(Guid channelId, ChatMessageDto[] batch, CancellationToken ct = default)
        {
            ChannelBatches.Add((channelId, batch));
            return ValueTask.CompletedTask;
        }
    }

    private static (SendPipeline Pipeline, IPresenceStore Presence, IMessageStore Store, RecordingLocalDelivery Delivery) CreateSut()
    {
        var nodeOptions = new NodeOptions { NodeId = "node-1" };
        var presence = new InMemoryPresenceStore();
        var sequencer = new InMemorySequencer();
        var dedupe = new InMemoryDedupeStore();
        var store = new InMemoryMessageStore();
        var membership = new InMemoryMembershipStore();
        var delivery = new RecordingLocalDelivery();
        var router = new InMemoryMessageRouter(presence, delivery, nodeOptions);
        var rateLimiter = new SendRateLimiter(new RateLimitOptions { Enabled = false });
        var batcher = new ChannelBatcher(router, new ChannelBatcherOptions());
        var pipeline = new SendPipeline(membership, dedupe, sequencer, store, router, rateLimiter, batcher);
        return (pipeline, presence, store, delivery);
    }

    [Fact]
    public async Task SendDirect_AssignsMonotonicSeq_AndDeliversToOnlineRecipient()
    {
        var (pipeline, presence, store, delivery) = CreateSut();
        await presence.SetOnlineAsync(InMemoryMembershipStore.BobId, "node-1");

        var ack1 = await pipeline.SendDirectAsync(
            InMemoryMembershipStore.DemoDmConversationId,
            InMemoryMembershipStore.AliceId,
            Guid.NewGuid(),
            "hello");

        var ack2 = await pipeline.SendDirectAsync(
            InMemoryMembershipStore.DemoDmConversationId,
            InMemoryMembershipStore.AliceId,
            Guid.NewGuid(),
            "world");

        Assert.Equal(1, ack1.Seq);
        Assert.Equal(2, ack2.Seq);
        Assert.Equal(2, delivery.DirectMessages.Count);
        Assert.Equal(InMemoryMembershipStore.BobId, delivery.DirectMessages[0].UserId);

        var replayed = await store.GetAfterSeqAsync(InMemoryMembershipStore.DemoDmConversationId, 0, 10);
        Assert.Equal(2, replayed.Count);
        Assert.Equal(1, replayed[0].Seq);
        Assert.Equal(2, replayed[1].Seq);
    }

    [Fact]
    public async Task SendDirect_DuplicateClientMsgId_ReturnsSameSeq_AndDeliversOnce()
    {
        var (pipeline, presence, _, delivery) = CreateSut();
        await presence.SetOnlineAsync(InMemoryMembershipStore.BobId, "node-1");

        var clientMsgId = Guid.NewGuid();

        var first = await pipeline.SendDirectAsync(
            InMemoryMembershipStore.DemoDmConversationId,
            InMemoryMembershipStore.AliceId,
            clientMsgId,
            "idempotent");

        var retry = await pipeline.SendDirectAsync(
            InMemoryMembershipStore.DemoDmConversationId,
            InMemoryMembershipStore.AliceId,
            clientMsgId,
            "idempotent");

        Assert.Equal(first.Seq, retry.Seq);
        Assert.Single(delivery.DirectMessages);
    }

    [Fact]
    public async Task SendDirect_NonMember_ThrowsUnauthorized()
    {
        var (pipeline, _, _, _) = CreateSut();
        var outsider = Guid.NewGuid();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(async () =>
            await pipeline.SendDirectAsync(
                InMemoryMembershipStore.DemoDmConversationId,
                outsider,
                Guid.NewGuid(),
                "unauthorized"));
    }

    [Fact]
    public async Task SendDirect_OfflineRecipient_PersistsWithoutLiveDelivery()
    {
        var (pipeline, _, store, delivery) = CreateSut();

        var ack = await pipeline.SendDirectAsync(
            InMemoryMembershipStore.DemoDmConversationId,
            InMemoryMembershipStore.AliceId,
            Guid.NewGuid(),
            "offline msg");

        Assert.Equal(1, ack.Seq);
        Assert.Empty(delivery.DirectMessages);

        var replayed = await store.GetAfterSeqAsync(InMemoryMembershipStore.DemoDmConversationId, 0, 10);
        Assert.Single(replayed);
        Assert.Equal("offline msg", replayed[0].Body);
    }
}
