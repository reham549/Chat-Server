using ReliableChatServer.DTOs.Messages;

namespace ReliableChatServer.Hubs;

public interface IChatClient
{
    Task ReceiveMessage(MessageDto message);
}
