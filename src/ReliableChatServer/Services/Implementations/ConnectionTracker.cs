using System.Collections.Concurrent;
using ReliableChatServer.Services.Interfaces;

namespace ReliableChatServer.Services.Implementations;

public sealed class ConnectionTracker : IConnectionTracker
{
    private readonly ConcurrentDictionary<(Guid UserId, Guid RoomId, string ConnectionId), byte> _subscriptions = new();
    // Keep one gate per valid room for this host's lifetime so waiting joins always share a gate.
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _roomGates = new();

    public async Task<IDisposable> LockRoomAsync(Guid roomId, CancellationToken cancellationToken = default)
    {
        var gate = _roomGates.GetOrAdd(roomId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        return new Lease(gate);
    }

    public void Track(Guid userId, Guid roomId, string connectionId) =>
        _subscriptions.TryAdd((userId, roomId, connectionId), 0);

    public void Untrack(Guid userId, Guid roomId, string connectionId) =>
        _subscriptions.TryRemove((userId, roomId, connectionId), out _);

    public IReadOnlyList<string> GetConnections(Guid userId, Guid roomId) =>
        _subscriptions.Keys.Where(x => x.UserId == userId && x.RoomId == roomId)
            .Select(x => x.ConnectionId).ToArray();

    public void RemoveConnection(string connectionId)
    {
        foreach (var key in _subscriptions.Keys.Where(x => x.ConnectionId == connectionId))
            _subscriptions.TryRemove(key, out _);
    }

    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}
