using Microsoft.EntityFrameworkCore;
using ReliableChatServer.Data;
using ReliableChatServer.DTOs.Rooms;
using ReliableChatServer.Exceptions;
using ReliableChatServer.Models;
using ReliableChatServer.Services.Interfaces;
using ReliableChatServer.Constants;
using Microsoft.AspNetCore.SignalR;
using ReliableChatServer.Hubs;

namespace ReliableChatServer.Services.Implementations;

public sealed class RoomService(AppDbContext db, IConnectionTracker tracker, IHubContext<ChatHub, IChatClient> hub) : IRoomService
{
public async Task<RoomResponse> CreateRoomAsync(
Guid callerId,
CreateRoomRequest request,
CancellationToken cancellationToken = default)
{
var name = request.Name?.Trim();

    if (string.IsNullOrWhiteSpace(name) || name.Length > StorageLimits.RoomName)
    {
        throw new ValidationException(
            new Dictionary<string, string[]>
            {
                ["Name"] = [$"Room name is required and must not exceed {StorageLimits.RoomName} characters."]
            });
    }

    await using var transaction =
        await db.Database.BeginTransactionAsync(cancellationToken);

    var room = new Room
    {
        Name = name,
        OwnerId = callerId,
        LastSequenceNumber = 0
    };

    db.Rooms.Add(room);

    var ownerMembership = new RoomMember
    {
        RoomId = room.Id,
        UserId = callerId
    };

    db.RoomMembers.Add(ownerMembership);

    await db.SaveChangesAsync(cancellationToken);
    await transaction.CommitAsync(cancellationToken);

    return MapToResponse(room, callerId);
}

public async Task<IReadOnlyList<RoomResponse>> GetUserRoomsAsync(
    Guid callerId,
    CancellationToken cancellationToken = default)
{
    var rooms = await db.Rooms
        .Where(room => db.RoomMembers.Any(member =>
            member.RoomId == room.Id &&
            member.UserId == callerId))
        .OrderByDescending(room => room.CreatedAt)
        .ToListAsync(cancellationToken);

    return rooms
        .Select(room => MapToResponse(room, callerId))
        .ToList();
}

public async Task AddMemberAsync(
    Guid callerId,
    Guid roomId,
    AddMemberRequest request,
    CancellationToken cancellationToken = default)
{
    var room = await db.Rooms
        .FirstOrDefaultAsync(
            room => room.Id == roomId,
            cancellationToken);

    if (room is null)
    {
        throw new NotFoundException("Room was not found.");
    }

    if (room.OwnerId != callerId)
    {
        throw new ForbiddenException(
            "Only the room owner can add members.");
    }

    var username = request.Username.Trim();

    var user = await db.Users
        .FirstOrDefaultAsync(
            user => user.Username == username,
            cancellationToken);

    if (user is null)
    {
        throw new NotFoundException("User was not found.");
    }

    var alreadyMember = await db.RoomMembers.AnyAsync(
        member => member.RoomId == roomId &&
                  member.UserId == user.Id,
        cancellationToken);

    if (alreadyMember)
    {
        throw new ConflictException(
            "User is already a member of this room.");
    }

    var membership = new RoomMember
    {
        RoomId = roomId,
        UserId = user.Id
    };

    db.RoomMembers.Add(membership);

    await db.SaveChangesAsync(cancellationToken);
}

public async Task RemoveMemberAsync(
    Guid callerId,
    Guid roomId,
    Guid memberId,
    CancellationToken cancellationToken = default)
{
    var room = await db.Rooms
        .FirstOrDefaultAsync(
            room => room.Id == roomId,
            cancellationToken);

    if (room is null)
    {
        throw new NotFoundException("Room was not found.");
    }

    var membership = await db.RoomMembers
        .FirstOrDefaultAsync(
            member => member.RoomId == roomId &&
                      member.UserId == memberId,
            cancellationToken);

    if (membership is null)
    {
        throw new NotFoundException(
            "Room membership was not found.");
    }

    if (memberId == room.OwnerId)
    {
        throw new ConflictException(
            "The room owner cannot be removed.");
    }

    var callerIsOwner = room.OwnerId == callerId;
    var callerRemovingSelf = callerId == memberId;

    if (!callerIsOwner && !callerRemovingSelf)
    {
        throw new ForbiddenException("You can only remove yourself from this room.");
    }

    using var roomLock = await tracker.LockRoomAsync(roomId, cancellationToken);
    db.RoomMembers.Remove(membership);

    await db.SaveChangesAsync(cancellationToken);
    // Complete eviction even if the REST caller disconnects after the database save.
    foreach (var connectionId in tracker.GetConnections(memberId, roomId))
    {
        await hub.Groups.RemoveFromGroupAsync(connectionId, SignalREvents.GroupName(roomId));
        tracker.Untrack(memberId, roomId, connectionId);
    }
}

private static RoomResponse MapToResponse(
    Room room,
    Guid callerId)
{
    return new RoomResponse(
        room.Id,
        room.Name,
        room.OwnerId,
        room.LastSequenceNumber,
        room.CreatedAt,
        room.OwnerId == callerId
    );
}
}
