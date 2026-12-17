using ReliableChatServer.Hubs;

namespace ReliableChatServer.Constants;

public static class SignalREvents
{
    public const string HubPath = "/hubs/chat";
    public const string JoinRoom = "JoinRoom";
    public const string LeaveRoom = "LeaveRoom";
    public const string SendMessage = "SendMessage";
    public const string Reconnect = "Reconnect";
    public const string ReceiveMessage = nameof(IChatClient.ReceiveMessage);
    public static string GroupName(Guid roomId) => $"room:{roomId}";
}
