using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ReliableChatServer.Data;
using ReliableChatServer.DTOs.Rooms;
using ReliableChatServer.Exceptions;
using ReliableChatServer.Models;
using ReliableChatServer.Services.Implementations;

namespace ReliableChatServer.UnitTests;

public sealed class RoomServiceTests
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

private static async Task<User> CreateUserAsync(
    AppDbContext db,
    string username)
{
    var user = new User
    {
        Username = username,
        Email = $"{username}@example.com",
        PasswordHash = "test-password-hash"
    };

    await db.Users.AddAsync(user);
    await db.SaveChangesAsync();

    return user;
}

[Fact]
public async Task Owner_ShouldNotAddThemselves()
{
    await using var db = CreateDbContext();

    var owner = await CreateUserAsync(db, "owner");

    var service = new RoomService(db);

    var room = await service.CreateRoomAsync(
        owner.Id,
        new CreateRoomRequest { Name = "Room" });

    await Assert.ThrowsAsync<ConflictException>(() =>
        service.AddMemberAsync(
            owner.Id,
            room.Id,
            new AddMemberRequest { Username = owner.Username }));
}

[Fact]
public async Task Owner_ShouldRemoveMember()
{
    await using var db = CreateDbContext();

    var owner = await CreateUserAsync(db, "owner");
    var member = await CreateUserAsync(db, "member");

    var service = new RoomService(db);

    var room = await service.CreateRoomAsync(
        owner.Id,
        new CreateRoomRequest { Name = "Room" });

    await service.AddMemberAsync(
        owner.Id,
        room.Id,
        new AddMemberRequest { Username = member.Username });

    await service.RemoveMemberAsync(
        owner.Id,
        room.Id,
        member.Id);

    Assert.False(await db.RoomMembers.AnyAsync(
        x => x.RoomId == room.Id && x.UserId == member.Id));
}

[Fact]
public async Task Member_ShouldRemoveThemselves()
{
    await using var db = CreateDbContext();

    var owner = await CreateUserAsync(db, "owner");
    var member = await CreateUserAsync(db, "member");

    var service = new RoomService(db);

    var room = await service.CreateRoomAsync(
        owner.Id,
        new CreateRoomRequest { Name = "Room" });

    await service.AddMemberAsync(
        owner.Id,
        room.Id,
        new AddMemberRequest { Username = member.Username });

    await service.RemoveMemberAsync(
        member.Id,
        room.Id,
        member.Id);

    Assert.False(await db.RoomMembers.AnyAsync(
        x => x.RoomId == room.Id && x.UserId == member.Id));
}

[Fact]
public async Task Member_ShouldNotRemoveAnotherMember()
{
    await using var db = CreateDbContext();

    var owner = await CreateUserAsync(db, "owner");
    var member1 = await CreateUserAsync(db, "member1");
    var member2 = await CreateUserAsync(db, "member2");

    var service = new RoomService(db);

    var room = await service.CreateRoomAsync(
        owner.Id,
        new CreateRoomRequest { Name = "Room" });

    await service.AddMemberAsync(
        owner.Id,
        room.Id,
        new AddMemberRequest { Username = member1.Username });

    await service.AddMemberAsync(
        owner.Id,
        room.Id,
        new AddMemberRequest { Username = member2.Username });

    await Assert.ThrowsAsync<ForbiddenException>(() =>
        service.RemoveMemberAsync(
            member1.Id,
            room.Id,
            member2.Id));
}

[Fact]
public async Task Owner_ShouldNotBeRemoved()
{
    await using var db = CreateDbContext();

    var owner = await CreateUserAsync(db, "owner");

    var service = new RoomService(db);

    var room = await service.CreateRoomAsync(
        owner.Id,
        new CreateRoomRequest { Name = "Room" });

    await Assert.ThrowsAsync<ConflictException>(() =>
        service.RemoveMemberAsync(
            owner.Id,
            room.Id,
            owner.Id));
}
}