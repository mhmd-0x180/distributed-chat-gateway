using Chat.Contracts;
using Chat.Core.Interfaces;

namespace Chat.Core.Services;

public sealed class SendPipeline
{
    public const int MaxBodyLength = 4096;

    private readonly IMembershipStore _membership;
    private readonly IDedupeStore _dedupe;
    private readonly ISequencer _sequencer;
    private readonly IMessageStore _messageStore;
    private readonly IMessageRouter _router;
    private readonly SendRateLimiter _rateLimiter;
    private readonly ChannelBatcher _channelBatcher;
    private readonly ChatMetrics? _metrics;

    public SendPipeline(
        IMembershipStore membership,
        IDedupeStore dedupe,
        ISequencer sequencer,
        IMessageStore messageStore,
        IMessageRouter router,
        SendRateLimiter rateLimiter,
        ChannelBatcher channelBatcher,
        ChatMetrics? metrics = null)
    {
        _membership = membership;
        _dedupe = dedupe;
        _sequencer = sequencer;
        _messageStore = messageStore;
        _router = router;
        _rateLimiter = rateLimiter;
        _channelBatcher = channelBatcher;
        _metrics = metrics;
    }

    public async ValueTask<AckDto> SendDirectAsync(
        Guid conversationId,
        Guid senderId,
        Guid clientMsgId,
        string body,
        CancellationToken ct = default)
    {
        ValidatePayload(clientMsgId, body);

        var role = await _membership.GetRoleAsync(conversationId, senderId, ct);
        if (role is null)
        {
            throw new UnauthorizedAccessException("User is not a member of this conversation.");
        }

        if (!_rateLimiter.TryAcquireUser(senderId))
        {
            throw new RateLimitExceededException("Per-user send rate limit exceeded.");
        }

        var existingSeq = await _dedupe.TryGetAsync(conversationId, senderId, clientMsgId, ct);
        if (existingSeq.HasValue)
        {
            return new AckDto { Seq = existingSeq.Value };
        }

        var seq = await _sequencer.NextAsync(conversationId, ct);

        var (inserted, canonicalSeq) = await _dedupe.TryRegisterAsync(conversationId, senderId, clientMsgId, seq, ct);
        if (!inserted)
        {
            return new AckDto { Seq = canonicalSeq };
        }

        var message = new ChatMessageDto
        {
            ConversationId = conversationId,
            Seq = seq,
            SenderId = senderId,
            ClientMsgId = clientMsgId,
            Body = body,
            SentAtUtcTicks = DateTime.UtcNow.Ticks
        };

        await _messageStore.EnqueuePersistAsync(message, ct);
        _metrics?.RecordMessageIn("dm");

        var recipientId = await _membership.GetDirectRecipientAsync(conversationId, senderId, ct);
        if (recipientId.HasValue)
        {
            await _router.RouteDirectAsync(recipientId.Value, message, ct);
        }

        return new AckDto { Seq = seq };
    }

    public async ValueTask<AckDto> SendToChannelAsync(
        Guid channelId,
        Guid senderId,
        Guid clientMsgId,
        string body,
        CancellationToken ct = default)
    {
        ValidatePayload(clientMsgId, body);

        var role = await _membership.GetRoleAsync(channelId, senderId, ct);
        if (role != MemberRole.Poster)
        {
            throw new UnauthorizedAccessException("Only users with poster role may send to this channel.");
        }

        if (!_rateLimiter.TryAcquireUser(senderId))
        {
            throw new RateLimitExceededException("Per-user send rate limit exceeded.");
        }

        if (!_rateLimiter.TryAcquireChannel(channelId))
        {
            throw new RateLimitExceededException("Channel send rate limit exceeded.");
        }

        var existingSeq = await _dedupe.TryGetAsync(channelId, senderId, clientMsgId, ct);
        if (existingSeq.HasValue)
        {
            return new AckDto { Seq = existingSeq.Value };
        }

        var seq = await _sequencer.NextAsync(channelId, ct);

        var (inserted, canonicalSeq) = await _dedupe.TryRegisterAsync(channelId, senderId, clientMsgId, seq, ct);
        if (!inserted)
        {
            return new AckDto { Seq = canonicalSeq };
        }

        var message = new ChatMessageDto
        {
            ConversationId = channelId,
            Seq = seq,
            SenderId = senderId,
            ClientMsgId = clientMsgId,
            Body = body,
            SentAtUtcTicks = DateTime.UtcNow.Ticks
        };

        await _messageStore.EnqueuePersistAsync(message, ct);
        _metrics?.RecordMessageIn("channel");

        if (!_channelBatcher.TryEnqueue(message))
        {
            throw new BackpressureException("Channel batcher queue is full; retry shortly.");
        }

        return new AckDto { Seq = seq };
    }

    public async ValueTask HandleDeliveryAckAsync(
        Guid conversationId,
        Guid recipientId,
        long seq,
        CancellationToken ct = default)
    {
        if (seq <= 0)
        {
            return;
        }

        var role = await _membership.GetRoleAsync(conversationId, recipientId, ct);
        if (role is null)
        {
            return;
        }

        var peerId = await _membership.GetDirectRecipientAsync(conversationId, recipientId, ct);
        if (!peerId.HasValue)
        {
            return;
        }

        var receipt = new DeliveryReceiptDto
        {
            ConversationId = conversationId,
            Seq = seq
        };

        await _router.RouteDeliveredAsync(peerId.Value, receipt, ct);
    }

    private static void ValidatePayload(Guid clientMsgId, string body)
    {
        if (clientMsgId == Guid.Empty)
        {
            throw new ArgumentException("clientMsgId must be non-empty.", nameof(clientMsgId));
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            throw new ArgumentException("Message body cannot be empty.", nameof(body));
        }

        if (body.Length > MaxBodyLength)
        {
            throw new ArgumentException($"Message body exceeds {MaxBodyLength} characters.", nameof(body));
        }
    }
}
