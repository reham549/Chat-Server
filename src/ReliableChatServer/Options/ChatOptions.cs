using ReliableChatServer.Constants;

namespace ReliableChatServer.Options;

public sealed class ChatOptions
{
    public const string SectionName = "Chat";
    public int MaxMessageLength { get; set; } = StorageLimits.MessageContent;
    public int PageSize { get; set; } = 50;
    public int MaxPageSize { get; set; } = 200;
}
