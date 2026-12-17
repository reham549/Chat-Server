namespace ReliableChatServer.DTOs.Messages;

public sealed record SendMessageRequest(Guid RoomId, Guid ClientMessageId, string Content);
public sealed record SendAck(Guid MessageId, long SequenceNumber, DateTime CreatedAt, bool Duplicate);
public sealed record MessageDto(Guid MessageId, Guid RoomId, Guid SenderId, string SenderUsername,
    long SequenceNumber, Guid ClientMessageId, string Content, DateTime CreatedAt);
public sealed record JoinRoomResult(long LastSequenceNumber);
public sealed record CatchUpPage(IReadOnlyList<MessageDto> Messages, bool HasMore);
    