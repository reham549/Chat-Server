using System.Net.Http.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using ReliableChatServer.Constants;
using ReliableChatServer.DTOs.Messages;
using ReliableChatServer.DTOs.Rooms;
using ReliableChatServer.Hubs;
using ReliableChatServer.Services.Interfaces;

namespace ReliableChatServer.IntegrationTests;

[Collection("PostgreSQL")]
public sealed class RoomSubscriptionTests(PostgresFixture fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Leave_or_membership_removal_stops_live_delivery(bool removeMember)
    {
        using var owner = await TestUser.RegisterAsync(fixture);
        using var member = await TestUser.RegisterAsync(fixture);
        var response = await owner.Client.PostAsJsonAsync("/api/rooms", new { Name = "Subscriptions" });
        var room = (await response.Content.ReadFromJsonAsync<RoomResponse>())!;
        await owner.Client.PostAsJsonAsync($"/api/rooms/{room.Id}/members", new { member.Auth.User.Username });
        await using var connection = HubTestClient.Create(fixture.Application, member.Auth.AccessToken);
        var messages = Channel.CreateUnbounded<MessageDto>();
        using var subscription = connection.On<MessageDto>(SignalREvents.ReceiveMessage, message => messages.Writer.TryWrite(message));
        await connection.StartAsync();
        var join = await connection.InvokeAsync<JoinRoomResult>(SignalREvents.JoinRoom, room.Id);
        Assert.Equal(0, join.LastSequenceNumber);
        var tracker = fixture.Application.Services.GetRequiredService<IConnectionTracker>();
        var connectionId = Assert.Single(tracker.GetConnections(member.Auth.User.Id, room.Id));
        var hub = fixture.Application.Services.GetRequiredService<IHubContext<ChatHub, IChatClient>>();
        MessageDto Message(long sequence) => new(Guid.NewGuid(), room.Id, owner.Auth.User.Id,
            owner.Auth.User.Username, sequence, Guid.NewGuid(), "Probe", DateTime.UtcNow);
        var before = Message(1);
        await hub.Clients.Group(SignalREvents.GroupName(room.Id)).ReceiveMessage(before);
        Assert.Equal(before.MessageId, (await messages.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10))).MessageId);

        if (removeMember)
            (await owner.Client.DeleteAsync($"/api/rooms/{room.Id}/members/{member.Auth.User.Id}")).EnsureSuccessStatusCode();
        else
            await connection.InvokeAsync(SignalREvents.LeaveRoom, room.Id);
        Assert.Empty(tracker.GetConnections(member.Auth.User.Id, room.Id));
        await hub.Clients.Group(SignalREvents.GroupName(room.Id)).ReceiveMessage(Message(2));
        // A direct message is an ordered barrier on the same socket: the removed group message must not precede it.
        var barrier = Message(3);
        await hub.Clients.Client(connectionId).ReceiveMessage(barrier);
        Assert.Equal(barrier.MessageId, (await messages.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10))).MessageId);
        if (removeMember)
            Assert.Contains("FORBIDDEN", (await Assert.ThrowsAsync<HubException>(() =>
                connection.InvokeAsync<JoinRoomResult>(SignalREvents.JoinRoom, room.Id))).Message);
    }

    [Fact]
    public async Task Non_member_cannot_join_room()
    {
        using var owner = await TestUser.RegisterAsync(fixture);
        using var outsider = await TestUser.RegisterAsync(fixture);
        var response = await owner.Client.PostAsJsonAsync("/api/rooms", new { Name = "Private" });
        var room = (await response.Content.ReadFromJsonAsync<RoomResponse>())!;
        await using var connection = HubTestClient.Create(fixture.Application, outsider.Auth.AccessToken);
        await connection.StartAsync();
        Assert.Contains("FORBIDDEN", (await Assert.ThrowsAsync<HubException>(() =>
            connection.InvokeAsync<JoinRoomResult>(SignalREvents.JoinRoom, room.Id))).Message);
    }
}
