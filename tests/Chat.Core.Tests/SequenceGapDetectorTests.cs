using Chat.Core.Services;
using Xunit;

namespace Chat.Core.Tests;

public sealed class SequenceGapDetectorTests
{
    [Fact]
    public void ContiguousSequence_ReportsNoGaps_AndAbsorbsDuplicates()
    {
        var detector = new SequenceGapDetector();
        var conv = Guid.NewGuid();

        var r1 = detector.Record(conv, 40);
        var r2 = detector.Record(conv, 41);
        var dup = detector.Record(conv, 41);

        Assert.False(r1.HasGap);
        Assert.False(r2.HasGap);
        Assert.True(dup.IsDuplicate);
        Assert.Equal(41, detector.GetHighestContiguousSeq(conv));
        Assert.Empty(detector.GetUnresolvedMissingSeqs(conv));
    }

    [Fact]
    public void MissingSequence_DetectsRange_AndResolvesAfterReplay()
    {
        var detector = new SequenceGapDetector();
        var conv = Guid.NewGuid();

        detector.Record(conv, 41);
        var gap = detector.Record(conv, 44);

        Assert.False(gap.IsDuplicate);
        Assert.True(gap.HasGap);
        Assert.Equal(42, gap.MissingFromSeq);
        Assert.Equal(43, gap.MissingToSeq);
        Assert.Equal(2, gap.MissingCount);
        Assert.Equal(41, detector.GetHighestContiguousSeq(conv));
        Assert.Equal(new long[] { 42, 43 }, detector.GetUnresolvedMissingSeqs(conv));

        // Replay fills 42 and 43 -> contiguous high-water mark advances to 44.
        detector.Record(conv, 42);
        detector.Record(conv, 43);

        Assert.Equal(44, detector.GetHighestContiguousSeq(conv));
        Assert.Empty(detector.GetUnresolvedMissingSeqs(conv));
    }
}
