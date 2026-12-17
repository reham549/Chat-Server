using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using ReliableChatServer.Data;
using ReliableChatServer.Models;
using ReliableChatServer.Options;
using ReliableChatServer.Services.Implementations;

namespace ReliableChatServer.UnitTests;

public sealed class SyncServiceTests
{
private static AppDbContext CreateDbContext()
{
var options = new DbContextOptionsBuilder<AppDbContext>()
.UseInMemoryDatabase(Guid.NewGuid().ToString())
.ConfigureWarnings(warnings =>
warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
.Options;

    return new AppDbContext(options);
}

private static async Task<(Room Room, User Owner)> CreateRoomAsync(
    AppDbContext db)
{
    var owner = new User
    {
        Username = "owner",
        Email = "owner@example.com",
        PasswordHash = "test-password-hash"
    };

    await db.Users.AddAsync(owner);

    var room = new Room
    {
        Name = "Test Room",
        OwnerId = owner.Id,
        Owner = owner
    };

    await db.Rooms.AddAsync(room);
    await db.SaveChangesAsync();

    return (room, owner);
}

private static async Task AddMessageAsync(
    AppDbContext db,
    Room room,
    User owner,
    long sequenceNumber)
{
    var message = new Message
    {
        RoomId = room.Id,
        Room = room,
        SenderId = owner.Id,
        Sender = owner,
        ClientMessageId = Guid.NewGuid(),
        SequenceNumber = sequenceNumber,
        Content = $"Message {sequenceNumber}"
    };

    await db.Messages.AddAsync(message);
}

private static SyncService CreateService(AppDbContext db)
{
    var access = new RoomAccessService(db);

    var options = Options.Create(new ChatOptions
    {
        MaxPageSize = 100
    });

    return new SyncService(db, access, options);
}

[Fact]
public async Task GetMissedMessages_ShouldReturnMessagesAfterLastSequence()
{
    await using var db = CreateDbContext();
    var (room, owner) = await CreateRoomAsync(db);

    await AddMessageAsync(db, room, owner, 1);
    await AddMessageAsync(db, room, owner, 2);
    await AddMessageAsync(db, room, owner, 3);
    await AddMessageAsync(db, room, owner, 4);
    await db.SaveChangesAsync();

    var service = CreateService(db);

    var result = await service.GetMissedMessagesAsync(
        room.Id, owner.Id, 2, 10);

    Assert.Equal(2, result.Messages.Count);
    Assert.Equal(3, result.Messages[0].SequenceNumber);
    Assert.Equal(4, result.Messages[1].SequenceNumber);
    Assert.False(result.HasMore);
}

[Fact]
public async Task GetMissedMessages_ShouldReturnMessagesInSequenceOrder()
{
    await using var db = CreateDbContext();
    var (room, owner) = await CreateRoomAsync(db);

    await AddMessageAsync(db, room, owner, 3);
    await AddMessageAsync(db, room, owner, 1);
    await AddMessageAsync(db, room, owner, 2);
    await db.SaveChangesAsync();

    var service = CreateService(db);

    var result = await service.GetMissedMessagesAsync(
        room.Id, owner.Id, 0, 10);

    Assert.Equal(
        new long[] { 1, 2, 3 },
        result.Messages.Select(m => m.SequenceNumber));

    Assert.False(result.HasMore);
}

[Fact]
public async Task GetMissedMessages_ShouldSetHasMoreWhenMoreMessagesExist()
{
    await using var db = CreateDbContext();
    var (room, owner) = await CreateRoomAsync(db);

    for (long i = 1; i <= 4; i++)
        await AddMessageAsync(db, room, owner, i);

    await db.SaveChangesAsync();

    var service = CreateService(db);

    var result = await service.GetMissedMessagesAsync(
        room.Id, owner.Id, 0, 2);

    Assert.Equal(2, result.Messages.Count);
    Assert.True(result.HasMore);
}

[Fact]
public async Task GetMissedMessages_ShouldReturnFalseHasMoreAtExactBoundary()
{
    await using var db = CreateDbContext();
    var (room, owner) = await CreateRoomAsync(db);

    await AddMessageAsync(db, room, owner, 1);
    await AddMessageAsync(db, room, owner, 2);
    await db.SaveChangesAsync();

    var service = CreateService(db);

    var result = await service.GetMissedMessagesAsync(room.Id, owner.Id, 0, 2);

    Assert.Equal(2, result.Messages.Count);
    Assert.False(result.HasMore);
}

[Fact]
public async Task GetMissedMessages_ShouldRejectNegativeLastSequence()
{
    await using var db = CreateDbContext();
    var (room, owner) = await CreateRoomAsync(db);

    var service = CreateService(db);

    await Assert.ThrowsAsync<ValidationException>(() =>
        service.GetMissedMessagesAsync(
            room.Id, owner.Id, -1, 10));
}

[Fact]
public async Task GetMissedMessages_ShouldRejectInvalidLimit()
{
    await using var db = CreateDbContext();
    var (room, owner) = await CreateRoomAsync(db);

    var service = CreateService(db);

    await Assert.ThrowsAsync<ValidationException>(() =>
        service.GetMissedMessagesAsync(
            room.Id, owner.Id, 0, 0));
}

[Fact]
public async Task GetMissedMessages_ShouldNotExceedMaximumPageSize()
{
    await using var db = CreateDbContext();
    var (room, owner) = await CreateRoomAsync(db);

    for (long i = 1; i <= 101; i++)
        await AddMessageAsync(db, room, owner, i);

    await db.SaveChangesAsync();

    var service = CreateService(db);

    var result = await service.GetMissedMessagesAsync(
        room.Id, owner.Id, 0, 500);

    Assert.Equal(100, result.Messages.Count);
    Assert.True(result.HasMore);
}
}