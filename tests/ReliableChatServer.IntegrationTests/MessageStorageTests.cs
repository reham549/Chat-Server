using Microsoft.EntityFrameworkCore;
using ReliableChatServer.Data;
using ReliableChatServer.DTOs.Messages;
using ReliableChatServer.Exceptions;
using ReliableChatServer.Models;
using ReliableChatServer.Services.Implementations;
using Microsoft.Extensions.Options;
using ReliableChatServer.Options;

namespace ReliableChatServer.IntegrationTests;

[Collection("PostgreSQL")]
public sealed class MessageStorageTests(PostgresFixture fixture)
{
    [Fact]
    public async Task Sequences_start_at_one_per_room_and_ACKs_reference_committed_messages()
    {
        await using var database = fixture.CreateDbContext();
        var (owner, firstRoom) = await SeedAsync(database);
        var secondRoom = new Room { Name = "Second", OwnerId = owner.Id };
        database.RoomMembers.Add(new RoomMember { Room = secondRoom, UserId = owner.Id });
        await database.SaveChangesAsync();
        var service = CreateService(database);
        var first = await service.SendAsync(owner.Id, new(firstRoom.Id, Guid.NewGuid(), "One"));
        var second = await service.SendAsync(owner.Id, new(firstRoom.Id, Guid.NewGuid(), "Two"));
        var other = await service.SendAsync(owner.Id, new(secondRoom.Id, Guid.NewGuid(), "Other"));
        Assert.Equal(1, first.SequenceNumber);
        Assert.Equal(2, second.SequenceNumber);
        Assert.Equal(1, other.SequenceNumber);
        await using var independent = fixture.CreateDbContext();
        Assert.Equal("One", (await independent.Messages.SingleAsync(x => x.Id == first.MessageId)).Content);
        Assert.Equal(2, (await independent.Rooms.SingleAsync(x => x.Id == firstRoom.Id)).LastSequenceNumber);
    }

    [Fact]
    public async Task Failure_after_counter_update_rolls_back_both_message_and_counter()
    {
        await using var database = fixture.CreateDbContext();
        var (owner, room) = await SeedAsync(database);
        var service = CreateService(database);
        var clientId = Guid.NewGuid();
        await service.SendAsync(owner.Id, new(room.Id, clientId, "Original"));
        // A storage length violation occurs after incrementing the counter, before commit.
        await Assert.ThrowsAsync<DbUpdateException>(() => service.SendAsync(owner.Id,
            new(room.Id, Guid.NewGuid(), new string('x', ReliableChatServer.Constants.StorageLimits.MessageContent + 1))));
        database.ChangeTracker.Clear();
        var next = await service.SendAsync(owner.Id, new(room.Id, Guid.NewGuid(), "Next"));
        Assert.Equal(2, next.SequenceNumber);
        await using var independent = fixture.CreateDbContext();
        Assert.Equal(2, await independent.Messages.CountAsync(x => x.RoomId == room.Id));
        Assert.Equal(2, (await independent.Rooms.SingleAsync(x => x.Id == room.Id)).LastSequenceNumber);
    }

    [Fact]
    public async Task Non_member_cannot_save_a_message()
    {
        await using var database = fixture.CreateDbContext();
        var (_, room) = await SeedAsync(database);
        var service = CreateService(database);
        await Assert.ThrowsAsync<ForbiddenException>(() => service.SendAsync(Guid.NewGuid(),
            new(room.Id, Guid.NewGuid(), "Forbidden")));
        Assert.False(await database.Messages.AnyAsync(x => x.RoomId == room.Id));
    }

    private static async Task<(User, Room)> SeedAsync(AppDbContext database)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var owner = new User { Username = suffix, Email = suffix + "@example.test", PasswordHash = "test-hash" };
        var room = new Room { Name = "Storage tests", Owner = owner };
        database.RoomMembers.Add(new RoomMember { Room = room, User = owner });
        await database.SaveChangesAsync();
        return (owner, room);
    }

    private static MessageService CreateService(AppDbContext database) => new(database, new RoomAccessService(database),
        Microsoft.Extensions.Options.Options.Create(new ChatOptions()));
}
