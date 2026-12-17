using ReliableChatServer.DTOs.Messages;

namespace ReliableChatServer.Services.Interfaces;

public interface IMessageService
{
    Task<SendAck> SendAsync(Guid userId, SendMessageRequest request, CancellationToken cancellationToken = default);
    Task<MessageDto> GetMessageAsync(Guid userId, Guid messageId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<MessageDto>> GetHistoryAsync(Guid roomId, Guid userId, long afterSequence = 0,
        int? limit = null, CancellationToken cancellationToken = default);
}
