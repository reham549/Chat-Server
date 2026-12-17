using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR.Client;
using ReliableChatServer.Constants;
using ReliableChatServer.DTOs.Messages;
using ReliableChatServer.DTOs.Rooms;

namespace ReliableChatServer.IntegrationTests;

[Collection("PostgreSQL")]
public sealed class LiveOrderEquivalenceTests(PostgresFixture fixture)
{
    [Fact]
    public async Task Concurrent_socket_senders_have_the_same_applied_order_as_each_other_and_history()
    {
        const int count = 40;
        using var alice = await TestUser.RegisterAsync(fixture);
        using var bob = await TestUser.RegisterAsync(fixture);
        var create = await alice.Client.PostAsJsonAsync("/api/rooms", new { Name = "Concurrent live order" });
        var room = (await create.Content.ReadFromJsonAsync<RoomResponse>())!;
        (await alice.Client.PostAsJsonAsync($"/api/rooms/{room.Id}/members", new { bob.Auth.User.Username })).EnsureSuccessStatusCode();
        await using var aliceSocket = HubTestClient.Create(fixture.Application, alice.Auth.AccessToken);
        await using var bobSocket = HubTestClient.Create(fixture.Application, bob.Auth.AccessToken);
        var aliceConversation = new OrderedTestConversation();
        var bobConversation = new OrderedTestConversation();
        using var aliceSubscription = aliceSocket.On<MessageDto>(SignalREvents.ReceiveMessage, aliceConversation.Receive);
        using var bobSubscription = bobSocket.On<MessageDto>(SignalREvents.ReceiveMessage, bobConversation.Receive);
        await aliceSocket.StartAsync();
        await bobSocket.StartAsync();
        await aliceSocket.InvokeAsync<JoinRoomResult>(SignalREvents.JoinRoom, room.Id);
        await bobSocket.InvokeAsync<JoinRoomResult>(SignalREvents.JoinRoom, room.Id);
        var acknowledgments = await Task.WhenAll(Enumerable.Range(0, count).Select(index =>
            (index % 2 == 0 ? aliceSocket : bobSocket).InvokeAsync<SendAck>(SignalREvents.SendMessage,
                new SendMessageRequest(room.Id, Guid.NewGuid(), $"Concurrent message {index}"))))
            .WaitAsync(TimeSpan.FromSeconds(30));
        await Task.WhenAll(aliceConversation.WaitForCountAsync(count), bobConversation.WaitForCountAsync(count));
        var history = (await alice.Client.GetFromJsonAsync<MessageDto[]>($"/api/rooms/{room.Id}/messages?limit={count}"))!;
        Assert.Equal(history, aliceConversation.Messages);
        Assert.Equal(history, bobConversation.Messages);
        Assert.Equal(Enumerable.Range(1, count).Select(x => (long)x), history.Select(x => x.SequenceNumber));
        Assert.Equal(acknowledgments.Select(x => x.MessageId).Order(), history.Select(x => x.MessageId).Order());
        Assert.Equal(count, aliceConversation.Arrivals);
        Assert.Equal(count, bobConversation.Arrivals);
    }

    [Fact]
    public void Reference_sequence_rules_buffer_out_of_order_messages_and_drop_duplicate_pushes()
    {
        var roomId = Guid.NewGuid();
        MessageDto Message(long sequence) => new(Guid.NewGuid(), roomId, Guid.NewGuid(), "Sender", sequence,
            Guid.NewGuid(), $"Message {sequence}", DateTime.UtcNow);
        var first = Message(1);
        var second = Message(2);
        var conversation = new OrderedTestConversation();
        conversation.Receive(second);
        Assert.Empty(conversation.Messages);
        conversation.Receive(first);
        conversation.Receive(second);
        Assert.Equal(new[] { first, second }, conversation.Messages);
    }
}
