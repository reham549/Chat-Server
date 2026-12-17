using ReliableChatServer.Models;

namespace ReliableChatServer.Services.Interfaces;

public interface ISyncService
{
    Task<MissedMessagesPage> GetMissedMessagesAsync(
        Guid roomId,
        long lastSequence,
        int limit,
        CancellationToken ct = default);
}

public sealed record MissedMessagesPage(
    IReadOnlyList<Message> Messages,
    bool HasMore);