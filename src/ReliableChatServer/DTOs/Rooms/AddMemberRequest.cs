using System.ComponentModel.DataAnnotations;
using ReliableChatServer.Constants;

namespace ReliableChatServer.DTOs.Rooms;

public sealed class AddMemberRequest
{
    [Required]
    [StringLength(StorageLimits.Username, MinimumLength = 1)]
    public string Username { get; init; } = string.Empty;
}
