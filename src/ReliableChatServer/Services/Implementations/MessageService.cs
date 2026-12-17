using Microsoft.EntityFrameworkCore;
using ReliableChatServer.Data;
using ReliableChatServer.DTOs.Messages;
using ReliableChatServer.Exceptions;
using ReliableChatServer.Models;
using ReliableChatServer.Services.Interfaces;
using Microsoft.Extensions.Options;
using ReliableChatServer.Options;
using Npgsql;

namespace ReliableChatServer.Services.Implementations;

public sealed class MessageService(AppDbContext database, IRoomAccessService access, IOptions<ChatOptions> options) : IMessageService
{
    public async Task<SendAck> SendAsync(Guid userId, SendMessageRequest request,
        CancellationToken cancellationToken = default)
    {
        await access.EnsureMemberAsync(request.RoomId, userId, cancellationToken);
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var existing = await FindAsync(request.RoomId, userId, request.ClientMessageId, cancellationToken);
        if (existing is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            return ToAck(existing, duplicate: true);
        }
        // Materialize before Single: composing LINQ SingleAsync over UPDATE ... RETURNING is invalid SQL.
        var sequences = await database.Database.SqlQuery<long>($"""
            UPDATE "Rooms" SET "LastSequenceNumber" = "LastSequenceNumber" + 1
            WHERE "Id" = {request.RoomId}
            RETURNING "LastSequenceNumber" AS "Value"
            """).ToListAsync(cancellationToken);
        if (sequences.Count == 0)
            throw new NotFoundException("Room was not found.");
        // Match PostgreSQL timestamp precision so original and retry ACKs have identical timestamps.
        var now = DateTime.UtcNow;
        var message = new Message
        {
            RoomId = request.RoomId, SenderId = userId, ClientMessageId = request.ClientMessageId,
            SequenceNumber = sequences.Single(), Content = request.Content,
            CreatedAt = new DateTime(now.Ticks - now.Ticks % 10, DateTimeKind.Utc)
        };
        database.Messages.Add(message);
        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "IX_Messages_RoomId_SenderId_ClientMessageId"
        })
        {
            // Another request committed this logical message after our initial lookup.
            // Roll back the counter increment and detach the failed insert before reading its winner.
            await transaction.RollbackAsync(cancellationToken);
            await transaction.DisposeAsync();
            database.ChangeTracker.Clear();
            var winner = await FindAsync(request.RoomId, userId, request.ClientMessageId, cancellationToken);
            if (winner is null)
                throw;
            return ToAck(winner, duplicate: true);
        }
        return ToAck(message, duplicate: false);
    }

    private Task<Message?> FindAsync(Guid roomId, Guid userId, Guid clientMessageId, CancellationToken cancellationToken) =>
        database.Messages.AsNoTracking().SingleOrDefaultAsync(x => x.RoomId == roomId &&
            x.SenderId == userId && x.ClientMessageId == clientMessageId, cancellationToken);

    private static SendAck ToAck(Message message, bool duplicate) =>
        new(message.Id, message.SequenceNumber, message.CreatedAt, duplicate);

    public async Task<MessageDto> GetMessageAsync(Guid userId, Guid messageId,
        CancellationToken cancellationToken = default)
    {
        var message = await Project(database.Messages.AsNoTracking().Where(x => x.Id == messageId))
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("Message was not found.");
        await access.EnsureMemberAsync(message.RoomId, userId, cancellationToken);
        return message;
    }

    public async Task<IReadOnlyList<MessageDto>> GetHistoryAsync(Guid roomId, Guid userId, long afterSequence = 0,
        int? limit = null, CancellationToken cancellationToken = default)
    {
        await access.EnsureMemberAsync(roomId, userId, cancellationToken);
        if (afterSequence < 0 || limit is <= 0)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["Cursor"] = ["afterSequence must be non-negative and limit must be positive."]
            });
        var pageSize = Math.Min(limit ?? options.Value.PageSize, options.Value.MaxPageSize);
        return await Project(database.Messages.AsNoTracking()
                .Where(x => x.RoomId == roomId && x.SequenceNumber > afterSequence)
                .OrderBy(x => x.SequenceNumber).Take(pageSize))
            .ToListAsync(cancellationToken);
    }

    private static IQueryable<MessageDto> Project(IQueryable<Message> query) => query.Select(x => new MessageDto(
        x.Id, x.RoomId, x.SenderId, x.Sender.Username, x.SequenceNumber, x.ClientMessageId, x.Content, x.CreatedAt));
}
