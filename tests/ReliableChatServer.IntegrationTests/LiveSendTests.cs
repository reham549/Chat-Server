using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using ReliableChatServer.Constants;
using ReliableChatServer.DTOs.Messages;
using ReliableChatServer.DTOs.Rooms;

namespace ReliableChatServer.IntegrationTests;

[Collection("PostgreSQL")]
public sealed class LiveSendTests(PostgresFixture fixture)
{
    [Fact]
    public async Task Sender_and_peer_receive_the_committed_message_and_ACK_matches_storage()
    {
        using var alice = await TestUser.RegisterAsync(fixture);
        using var bob = await TestUser.RegisterAsync(fixture);
        var response = await alice.Client.PostAsJsonAsync("/api/rooms", new { Name = "Live sends" });
        var room = (await response.Content.ReadFromJsonAsync<RoomResponse>())!;
        (await alice.Client.PostAsJsonAsync($"/api/rooms/{room.Id}/members", new { bob.Auth.User.Username })).EnsureSuccessStatusCode();
        await using var sender = HubTestClient.Create(fixture.Application, alice.Auth.AccessToken);
        await using var receiver = HubTestClient.Create(fixture.Application, bob.Auth.AccessToken);
        var senderMessage = new TaskCompletionSource<MessageDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var peerMessage = new TaskCompletionSource<MessageDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var senderSubscription = sender.On<MessageDto>(SignalREvents.ReceiveMessage, message => senderMessage.TrySetResult(message));
        using var peerSubscription = receiver.On<MessageDto>(SignalREvents.ReceiveMessage, message => peerMessage.TrySetResult(message));
        await sender.StartAsync();
        await receiver.StartAsync();
        await sender.InvokeAsync<JoinRoomResult>(SignalREvents.JoinRoom, room.Id);
        await receiver.InvokeAsync<JoinRoomResult>(SignalREvents.JoinRoom, room.Id);
        var clientMessageId = Guid.NewGuid();
        var ack = await sender.InvokeAsync<SendAck>(SignalREvents.SendMessage,
            new SendMessageRequest(room.Id, clientMessageId, "Hello Bob"));
        await using var database = fixture.CreateDbContext();
        var stored = await database.Messages.SingleAsync(x => x.Id == ack.MessageId);
        Assert.Equal(ack.SequenceNumber, stored.SequenceNumber);
        Assert.Equal(clientMessageId, stored.ClientMessageId);
        Assert.False(ack.Duplicate);
        var delivered = await peerMessage.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(ack.MessageId, delivered.MessageId);
        Assert.Equal(alice.Auth.User.Username, delivered.SenderUsername);
        Assert.Equal("Hello Bob", delivered.Content);
        Assert.Equal(delivered, await senderMessage.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("whitespace")]
    [InlineData("oversized")]
    [InlineData("missing-client-id")]
    [InlineData("null")]
    public async Task Invalid_messages_return_stable_error_and_save_nothing(string scenario)
    {
        using var user = await TestUser.RegisterAsync(fixture);
        var response = await user.Client.PostAsJsonAsync("/api/rooms", new { Name = "Validation" });
        var room = (await response.Content.ReadFromJsonAsync<RoomResponse>())!;
        await using var sender = HubTestClient.Create(fixture.Application, user.Auth.AccessToken);
        await sender.StartAsync();
        SendMessageRequest? request = scenario == "null" ? null : new(room.Id,
            scenario == "missing-client-id" ? Guid.Empty : Guid.NewGuid(), scenario switch
            {
                "empty" => "", "whitespace" => "   ", "oversized" => new string('x', StorageLimits.MessageContent + 1), _ => "Valid"
            });
        Assert.Contains("VALIDATION_FAILED", (await Assert.ThrowsAsync<HubException>(() =>
            sender.InvokeAsync<SendAck>(SignalREvents.SendMessage, request))).Message);
        await using var database = fixture.CreateDbContext();
        Assert.False(await database.Messages.AnyAsync(x => x.RoomId == room.Id));
        Assert.Equal(0, (await database.Rooms.SingleAsync(x => x.Id == room.Id)).LastSequenceNumber);
    }
}
