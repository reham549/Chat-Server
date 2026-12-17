using System.Net.Http.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR.Client;
using ReliableChatServer.Constants;
using ReliableChatServer.DTOs.Messages;
using ReliableChatServer.DTOs.Rooms;

namespace ReliableChatServer.IntegrationTests;

[Collection("PostgreSQL")]
public sealed class RetryBroadcastTests(PostgresFixture fixture)
{
    [Fact]
    public async Task Duplicate_send_rebroadcasts_stored_payload_and_sequence_rules_display_it_once()
    {
        using var user = await TestUser.RegisterAsync(fixture);
        var create = await user.Client.PostAsJsonAsync("/api/rooms", new { Name = "Retry broadcasts" });
        var room = (await create.Content.ReadFromJsonAsync<RoomResponse>())!;
        await using var socket = HubTestClient.Create(fixture.Application, user.Auth.AccessToken);
        var raw = Channel.CreateUnbounded<MessageDto>();
        var conversation = new OrderedTestConversation();
        using var subscription = socket.On<MessageDto>(SignalREvents.ReceiveMessage, message =>
        {
            conversation.Receive(message);
            raw.Writer.TryWrite(message);
        });
        await socket.StartAsync();
        await socket.InvokeAsync<JoinRoomResult>(SignalREvents.JoinRoom, room.Id);
        var request = new SendMessageRequest(room.Id, Guid.NewGuid(), "Stored payload");
        var original = await socket.InvokeAsync<SendAck>(SignalREvents.SendMessage, request);
        var firstPush = await raw.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        var retry = await socket.InvokeAsync<SendAck>(SignalREvents.SendMessage, request with { Content = "Do not overwrite" });
        var replay = await raw.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(original with { Duplicate = true }, retry);
        Assert.Equal(firstPush, replay);
        Assert.Equal("Stored payload", Assert.Single(conversation.Messages).Content);
        Assert.Equal(2, conversation.Arrivals);
    }
}
