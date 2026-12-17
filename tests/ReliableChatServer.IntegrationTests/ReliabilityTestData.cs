using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ReliableChatServer.Data;
using ReliableChatServer.Models;
using ReliableChatServer.Options;
using ReliableChatServer.Services.Implementations;

namespace ReliableChatServer.IntegrationTests;

internal static class ReliabilityTestData
{
    public static async Task<(User Owner, Room Room)> CreateRoomAsync(PostgresFixture fixture)
    {
        await using var database = fixture.CreateDbContext();
        var suffix = Guid.NewGuid().ToString("N");
        var owner = new User { Username = suffix, Email = suffix + "@example.test", PasswordHash = "test-only" };
        var room = new Room { Owner = owner, Name = "Reliability" };
        database.RoomMembers.Add(new RoomMember { Room = room, User = owner });
        await database.SaveChangesAsync();
        return (owner, room);
    }

    public static MessageService Service(AppDbContext database) => new(database, new RoomAccessService(database),
        Microsoft.Extensions.Options.Options.Create(new ChatOptions()));

    public static AppDbContext Context(PostgresFixture fixture, params IInterceptor[] interceptors) => new(
        new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(fixture.Database.GetConnectionString())
            .AddInterceptors(interceptors).Options);
}
