using Microsoft.EntityFrameworkCore;
using ReliableChatServer.Constants;
using ReliableChatServer.Data;
using ReliableChatServer.Models;
using ReliableChatServer.Services.Interfaces;

namespace ReliableChatServer.Services.Implementations;

public sealed class SyncService(AppDbContext db) : ISyncService
{
public async Task<MissedMessagesPage> GetMissedMessagesAsync(
Guid roomId,
long lastSequence,
int limit,
CancellationToken ct = default)
{
if (lastSequence < 0)
throw new ArgumentOutOfRangeException(
nameof(lastSequence),
"Last sequence cannot be negative.");

    if (limit < 1)
        throw new ArgumentOutOfRangeException(
            nameof(limit),
            "Page size must be at least 1.");

    var pageSize = Math.Min(limit, SyncLimits.MaxPageSize);

    var rows = await db.Messages
        .AsNoTracking()
        .Where(m =>
            m.RoomId == roomId &&
            m.SequenceNumber > lastSequence)
        .OrderBy(m => m.SequenceNumber)
        .Take(pageSize + 1)
        .ToListAsync(ct);

    var hasMore = rows.Count > pageSize;

    var messages = rows
        .Take(pageSize)
        .ToList();

    return new MissedMessagesPage(messages, hasMore);
}
}