using ReliableChatServer.DTOs.Messages;

namespace ReliableChatServer.Services.Interfaces;

public interface ISyncService
{
    Task<CatchUpPage> GetMissedMessagesAsync(
        Guid roomId,
        Guid userId,
        long lastSequence,
        int pageSize,
        CancellationToken cancellationToken = default);
}