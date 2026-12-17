namespace ReliableChatServer.Services.Interfaces;

public interface IConnectionTracker
{
    Task<IDisposable> LockRoomAsync(Guid roomId, CancellationToken cancellationToken = default);
    void Track(Guid userId, Guid roomId, string connectionId);
    void Untrack(Guid userId, Guid roomId, string connectionId);
    IReadOnlyList<string> GetConnections(Guid userId, Guid roomId);
    void RemoveConnection(string connectionId);
}
