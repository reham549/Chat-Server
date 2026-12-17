using Microsoft.EntityFrameworkCore;
using ReliableChatServer.DTOs.Messages;
using ReliableChatServer.Models;

namespace ReliableChatServer.IntegrationTests;

[Collection("PostgreSQL")]
public sealed class MessageRetryTests(PostgresFixture fixture)
{
    [Fact]
    public async Task Retry_returns_the_original_ACK_without_incrementing_the_room_counter()
    {
        var (owner, room) = await ReliabilityTestData.CreateRoomAsync(fixture);
        var request = new SendMessageRequest(room.Id, Guid.NewGuid(), "Original payload");
        await using var firstContext = fixture.CreateDbContext();
        var original = await ReliabilityTestData.Service(firstContext).SendAsync(owner.Id, request);
        await using var retryContext = fixture.CreateDbContext();
        var retry = await ReliabilityTestData.Service(retryContext).SendAsync(owner.Id, request with { Content = "Changed retry" });
        Assert.False(original.Duplicate);
        Assert.Equal(original with { Duplicate = true }, retry);
        await using var database = fixture.CreateDbContext();
        Assert.Equal("Original payload", (await database.Messages.SingleAsync(x => x.RoomId == room.Id)).Content);
        Assert.Equal(1, (await database.Rooms.SingleAsync(x => x.Id == room.Id)).LastSequenceNumber);
    }

    [Fact]
    public async Task Retry_identity_is_scoped_to_room_and_sender()
    {
        var (owner, room) = await ReliabilityTestData.CreateRoomAsync(fixture);
        var clientId = Guid.NewGuid();
        await using var database = fixture.CreateDbContext();
        var suffix = Guid.NewGuid().ToString("N");
        var peer = new User { Username = suffix, Email = suffix + "@example.test", PasswordHash = "test-only" };
        var otherRoom = new Room { Name = "Other room", OwnerId = owner.Id };
        database.RoomMembers.Add(new RoomMember { RoomId = room.Id, User = peer });
        database.RoomMembers.Add(new RoomMember { Room = otherRoom, UserId = owner.Id });
        await database.SaveChangesAsync();
        var service = ReliabilityTestData.Service(database);
        var first = await service.SendAsync(owner.Id, new(room.Id, clientId, "Owner"));
        var second = await service.SendAsync(peer.Id, new(room.Id, clientId, "Peer"));
        var third = await service.SendAsync(owner.Id, new(otherRoom.Id, clientId, "Other room"));
        Assert.False(second.Duplicate);
        Assert.False(third.Duplicate);
        Assert.Equal(3, new[] { first.MessageId, second.MessageId, third.MessageId }.Distinct().Count());
        Assert.Equal(2, second.SequenceNumber);
        Assert.Equal(1, third.SequenceNumber);
    }
}
