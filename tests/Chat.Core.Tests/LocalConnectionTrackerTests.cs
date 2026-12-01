using Chat.Core.Services;
using Xunit;

namespace Chat.Core.Tests;

public sealed class LocalConnectionTrackerTests
{
    [Fact]
    public void MultiConnectionUser_RemainsPresentUntilFinalConnectionCloses()
    {
        var tracker = new LocalConnectionTracker();
        var userId = Guid.NewGuid();

        Assert.True(tracker.OnConnected(userId));
        Assert.False(tracker.OnConnected(userId));
        Assert.Equal(2, tracker.ActiveConnections);
        Assert.Equal(1, tracker.ActiveUsers);

        Assert.False(tracker.OnDisconnected(userId));
        Assert.Equal(1, tracker.ActiveConnections);
        Assert.Single(tracker.SnapshotActiveUsers());

        Assert.True(tracker.OnDisconnected(userId));
        Assert.Equal(0, tracker.ActiveConnections);
        Assert.Empty(tracker.SnapshotActiveUsers());
    }
}
