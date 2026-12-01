namespace Chat.Core.Services;

public readonly record struct GapCheckResult(
    bool IsDuplicate,
    bool HasGap,
    long MissingFromSeq,
    long MissingToSeq,
    long MissingCount);

/// <summary>
/// Pure per-conversation sequence continuity tracker used by clients and unit tests.
/// Detects gaps (e.g. received 41 then 43 -> missing 42..42) and absorbs out-of-order replays or duplicates.
/// </summary>
public sealed class SequenceGapDetector
{
    private readonly Dictionary<Guid, ConversationState> _states = new();

    private sealed class ConversationState
    {
        public long HighestContiguousSeq;
        public long HighestSeenSeq;
        public HashSet<long> SeenSeqs { get; } = new();
    }

    public GapCheckResult Record(Guid conversationId, long seq)
    {
        if (seq <= 0)
        {
            return new GapCheckResult(IsDuplicate: true, HasGap: false, 0, 0, 0);
        }

        if (!_states.TryGetValue(conversationId, out var state))
        {
            state = new ConversationState();
            _states[conversationId] = state;
        }

        if (!state.SeenSeqs.Add(seq))
        {
            return new GapCheckResult(IsDuplicate: true, HasGap: false, 0, 0, 0);
        }

        // First message observed for this conversation establishes the baseline.
        if (state.HighestSeenSeq == 0)
        {
            state.HighestContiguousSeq = seq;
            state.HighestSeenSeq = seq;
            return new GapCheckResult(IsDuplicate: false, HasGap: false, 0, 0, 0);
        }

        if (seq > state.HighestSeenSeq)
        {
            var prevHighest = state.HighestSeenSeq;
            state.HighestSeenSeq = seq;
            AdvanceContiguous(state);

            if (seq > prevHighest + 1)
            {
                var from = prevHighest + 1;
                var to = seq - 1;
                return new GapCheckResult(
                    IsDuplicate: false,
                    HasGap: true,
                    MissingFromSeq: from,
                    MissingToSeq: to,
                    MissingCount: to - from + 1);
            }

            return new GapCheckResult(IsDuplicate: false, HasGap: false, 0, 0, 0);
        }

        // Out-of-order or replayed message filling an earlier gap.
        AdvanceContiguous(state);
        return new GapCheckResult(IsDuplicate: false, HasGap: false, 0, 0, 0);
    }

    public long GetHighestContiguousSeq(Guid conversationId)
    {
        return _states.TryGetValue(conversationId, out var state) ? state.HighestContiguousSeq : 0;
    }

    public IReadOnlyList<long> GetUnresolvedMissingSeqs(Guid conversationId)
    {
        if (!_states.TryGetValue(conversationId, out var state) || state.HighestContiguousSeq >= state.HighestSeenSeq)
        {
            return Array.Empty<long>();
        }

        var missing = new List<long>();
        for (var s = state.HighestContiguousSeq + 1; s < state.HighestSeenSeq; s++)
        {
            if (!state.SeenSeqs.Contains(s))
            {
                missing.Add(s);
            }
        }

        return missing;
    }

    private static void AdvanceContiguous(ConversationState state)
    {
        while (state.SeenSeqs.Contains(state.HighestContiguousSeq + 1))
        {
            state.HighestContiguousSeq++;
        }
    }
}
