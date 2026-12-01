using System.Collections.Concurrent;

namespace Chat.Core.Services;

/// <summary>
/// Tracks users connected to THIS gateway node with per-user connection reference counts.
/// Powers batched presence heartbeats and ensures closing one tab does not clear presence
/// while another connection for the same user remains active.
/// </summary>
public sealed class LocalConnectionTracker
{
    private readonly ConcurrentDictionary<Guid, int> _userCounts = new();
    private long _totalConnections;

    public long ActiveConnections => Math.Max(0, Volatile.Read(ref _totalConnections));
    public int ActiveUsers => _userCounts.Count;

    /// <summary>
    /// Registers a local connection. Returns true if this is the user's first active connection on this node.
    /// </summary>
    public bool OnConnected(Guid userId)
    {
        Interlocked.Increment(ref _totalConnections);
        var count = _userCounts.AddOrUpdate(userId, 1, static (_, current) => current + 1);
        return count == 1;
    }

    /// <summary>
    /// Unregisters a local connection. Returns true if the user now has zero active connections on this node.
    /// </summary>
    public bool OnDisconnected(Guid userId)
    {
        Interlocked.Decrement(ref _totalConnections);

        while (_userCounts.TryGetValue(userId, out var current))
        {
            if (current <= 1)
            {
                if (_userCounts.TryRemove(new KeyValuePair<Guid, int>(userId, current)))
                {
                    return true;
                }
            }
            else
            {
                if (_userCounts.TryUpdate(userId, current - 1, current))
                {
                    return false;
                }
            }
        }

        return true;
    }

    public List<Guid> SnapshotActiveUsers()
    {
        var snapshot = new List<Guid>(_userCounts.Count);
        foreach (var kvp in _userCounts)
        {
            if (kvp.Value > 0)
            {
                snapshot.Add(kvp.Key);
            }
        }

        return snapshot;
    }
}
