using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

using ReliableChatServer.Data;
using ReliableChatServer.DTOs.Messages;
using ReliableChatServer.Exceptions;
using ReliableChatServer.Options;
using ReliableChatServer.Services.Interfaces;

namespace ReliableChatServer.Services.Implementations;

public sealed class SyncService(
AppDbContext database,
IRoomAccessService access,
IOptions<ChatOptions> options) : ISyncService
{
public async Task<CatchUpPage> GetMissedMessagesAsync(
Guid roomId,
Guid userId,
long lastSequence,
int pageSize,
CancellationToken cancellationToken = default)
{
await access.EnsureMemberAsync(roomId, userId, cancellationToken);

    if (lastSequence < 0 || pageSize <= 0)
    {
        throw new ValidationException(new Dictionary<string, string[]>
        {
            ["Cursor"] = ["lastSequence must be non-negative and pageSize must be positive."]
        });
    }

    var query = database.Messages
        .AsNoTracking()
        .Where(message =>
            message.RoomId == roomId &&
            message.SequenceNumber > lastSequence);

    var page = await query
        .OrderBy(message => message.SequenceNumber)
        .Take(Math.Min(pageSize, options.Value.MaxPageSize))
        .Select(message => new MessageDto(
            message.Id,
            message.RoomId,
            message.SenderId,
            message.Sender.Username,
            message.SequenceNumber,
            message.ClientMessageId,
            message.Content,
            message.CreatedAt))
        .ToListAsync(cancellationToken);

    var hasMore = page.Count > 0 && await query.AnyAsync(
        message => message.SequenceNumber > page[page.Count - 1].SequenceNumber,
        cancellationToken);

    return new CatchUpPage(page, hasMore);
}
}