using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using ReliableChatServer.DTOs.Auth;
using ReliableChatServer.DTOs.Rooms;

namespace ReliableChatServer.IntegrationTests;

[Collection("PostgreSQL")]
public sealed class IdentityAndRoomTests(PostgresFixture fixture)
{
    [Theory]
    [InlineData("POST", "/api/rooms")]
    [InlineData("GET", "/api/rooms")]
    [InlineData("POST", "/api/rooms/00000000-0000-0000-0000-000000000001/members")]
    [InlineData("DELETE", "/api/rooms/00000000-0000-0000-0000-000000000001/members/00000000-0000-0000-0000-000000000002")]
    public async Task Room_endpoints_require_authentication(string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = JsonContent.Create(new { Name = "Room", Username = "someone" })
        };
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.Client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Registration_login_and_conflict_statuses_are_correct()
    {
        using var user = await TestUser.RegisterAsync(fixture);
        var login = await fixture.Client.PostAsJsonAsync("/api/auth/login", new
        {
            UsernameOrEmail = user.Auth.User.Email, user.Password
        });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal(user.Auth.User.Id, (await login.Content.ReadFromJsonAsync<AuthResponse>())!.User.Id);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.Client.PostAsJsonAsync("/api/auth/login", new
        {
            UsernameOrEmail = user.Auth.User.Username, Password = "Wrong-password!"
        })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await fixture.Client.PostAsJsonAsync("/api/auth/register", new
        {
            user.Auth.User.Username, user.Auth.User.Email, user.Password
        })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.Client.PostAsJsonAsync("/api/auth/register", new
        {
            Username = "", Email = "invalid", Password = "short"
        })).StatusCode);
        await using var database = fixture.CreateDbContext();
        var stored = await database.Users.SingleAsync(x => x.Id == user.Auth.User.Id);
        Assert.NotEqual(user.Password, stored.PasswordHash);
        Assert.DoesNotContain("passwordHash", await login.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Alice_manages_room_Bob_can_leave_and_Carol_is_rejected()
    {
        using var alice = await TestUser.RegisterAsync(fixture);
        using var bob = await TestUser.RegisterAsync(fixture);
        using var carol = await TestUser.RegisterAsync(fixture);
        var create = await alice.Client.PostAsJsonAsync("/api/rooms", new { Name = "Private room" });
        Assert.Equal(HttpStatusCode.OK, create.StatusCode);
        var room = (await create.Content.ReadFromJsonAsync<RoomResponse>())!;
        Assert.Equal(alice.Auth.User.Id, room.OwnerId);
        var membersPath = $"/api/rooms/{room.Id}/members";
        Assert.Equal(HttpStatusCode.NoContent, (await alice.Client.PostAsJsonAsync(membersPath,
            new { bob.Auth.User.Username })).StatusCode);
        Assert.Contains((await bob.Client.GetFromJsonAsync<RoomResponse[]>("/api/rooms"))!, x => x.Id == room.Id);
        Assert.DoesNotContain((await carol.Client.GetFromJsonAsync<RoomResponse[]>("/api/rooms"))!, x => x.Id == room.Id);
        Assert.Equal(HttpStatusCode.Forbidden, (await carol.Client.PostAsJsonAsync(membersPath,
            new { carol.Auth.User.Username })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await carol.Client.DeleteAsync($"{membersPath}/{bob.Auth.User.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await alice.Client.PostAsJsonAsync(membersPath,
            new { bob.Auth.User.Username })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await alice.Client.DeleteAsync($"{membersPath}/{alice.Auth.User.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await bob.Client.DeleteAsync($"{membersPath}/{bob.Auth.User.Id}")).StatusCode);
        await alice.Client.PostAsJsonAsync(membersPath, new { bob.Auth.User.Username });
        Assert.Equal(HttpStatusCode.NoContent, (await alice.Client.DeleteAsync($"{membersPath}/{bob.Auth.User.Id}")).StatusCode);
        Assert.DoesNotContain((await bob.Client.GetFromJsonAsync<RoomResponse[]>("/api/rooms"))!, x => x.Id == room.Id);
    }
}
