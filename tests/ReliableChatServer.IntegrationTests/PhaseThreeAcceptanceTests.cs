using System.Net;
using System.Net.Http.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.EntityFrameworkCore;
using ReliableChatServer.Constants;
using ReliableChatServer.DTOs.Messages;
using ReliableChatServer.DTOs.Rooms;
using ReliableChatServer.Services.Implementations;
using ReliableChatServer.Services.Interfaces;

namespace ReliableChatServer.IntegrationTests;

[Collection("PostgreSQL")]
public sealed class PhaseThreeAcceptanceTests(PostgresFixture fixture)
{
    [Fact]
    public async Task Alice_and_Bob_chat_live_Carol_is_rejected_and_every_ACK_is_durable()
    {
        using var alice = await TestUser.RegisterAsync(fixture);
        using var bob = await TestUser.RegisterAsync(fixture);
        using var carol = await TestUser.RegisterAsync(fixture);
        var create = await alice.Client.PostAsJsonAsync("/api/rooms", new { Name = "Phase 3 acceptance" });
        var room = (await create.Content.ReadFromJsonAsync<RoomResponse>())!;
        (await alice.Client.PostAsJsonAsync($"/api/rooms/{room.Id}/members", new { bob.Auth.User.Username })).EnsureSuccessStatusCode();
        await using var aliceSocket = HubTestClient.Create(fixture.Application, alice.Auth.AccessToken);
        await using var bobSocket = HubTestClient.Create(fixture.Application, bob.Auth.AccessToken);
        await using var carolSocket = HubTestClient.Create(fixture.Application, carol.Auth.AccessToken);
        var aliceMessages = Channel.CreateUnbounded<MessageDto>();
        var bobMessages = Channel.CreateUnbounded<MessageDto>();
        using var aliceSubscription = aliceSocket.On<MessageDto>(SignalREvents.ReceiveMessage, message => aliceMessages.Writer.TryWrite(message));
        using var bobSubscription = bobSocket.On<MessageDto>(SignalREvents.ReceiveMessage, message => bobMessages.Writer.TryWrite(message));
        await aliceSocket.StartAsync();
        await bobSocket.StartAsync();
        await carolSocket.StartAsync();
        await aliceSocket.InvokeAsync<JoinRoomResult>(SignalREvents.JoinRoom, room.Id);
        await bobSocket.InvokeAsync<JoinRoomResult>(SignalREvents.JoinRoom, room.Id);
        Assert.Contains("FORBIDDEN", (await Assert.ThrowsAsync<HubException>(() =>
            carolSocket.InvokeAsync<JoinRoomResult>(SignalREvents.JoinRoom, room.Id))).Message);
        Assert.Contains("FORBIDDEN", (await Assert.ThrowsAsync<HubException>(() =>
            carolSocket.InvokeAsync<SendAck>(SignalREvents.SendMessage,
                new SendMessageRequest(room.Id, Guid.NewGuid(), "Intrusion")))).Message);
        Assert.Equal(HttpStatusCode.Forbidden, (await carol.Client.GetAsync($"/api/rooms/{room.Id}/messages")).StatusCode);

        var acknowledgments = new List<SendAck>();
        foreach (var (socket, content) in new[] { (aliceSocket, "Hello Bob"), (bobSocket, "Hello Alice") })
        {
            var ack = await socket.InvokeAsync<SendAck>(SignalREvents.SendMessage,
                new SendMessageRequest(room.Id, Guid.NewGuid(), content));
            // A fresh database connection must see the row as soon as the ACK arrives.
            await using var database = fixture.CreateDbContext();
            var row = await database.Messages.SingleAsync(x => x.Id == ack.MessageId);
            Assert.Equal(content, row.Content);
            Assert.Equal(ack.SequenceNumber, row.SequenceNumber);
            acknowledgments.Add(ack);
            var aliceMessage = await aliceMessages.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            var bobMessage = await bobMessages.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(ack.MessageId, aliceMessage.MessageId);
            Assert.Equal(aliceMessage, bobMessage);
        }

        var history = (await bob.Client.GetFromJsonAsync<MessageDto[]>($"/api/rooms/{room.Id}/messages"))!;
        Assert.Equal(acknowledgments.Select(x => x.MessageId), history.Select(x => x.MessageId));
        Assert.Equal(new long[] { 1, 2 }, history.Select(x => x.SequenceNumber));
        await using var finalDatabase = fixture.CreateDbContext();
        Assert.Equal(2, await finalDatabase.Messages.CountAsync(x => x.RoomId == room.Id));
    }

    [Fact]
    public async Task Actual_socket_disconnect_cleans_up_all_tracker_entries()
    {
        var tracker = new RecordingTracker();
        await using var application = fixture.Application.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IConnectionTracker>();
                services.AddSingleton<IConnectionTracker>(tracker);
            }));
        using var owner = await TestUser.RegisterAsync(fixture);
        var create = await owner.Client.PostAsJsonAsync("/api/rooms", new { Name = "Disconnect" });
        var room = (await create.Content.ReadFromJsonAsync<RoomResponse>())!;
        await using var socket = HubTestClient.Create(application, owner.Auth.AccessToken);
        await socket.StartAsync();
        await socket.InvokeAsync<JoinRoomResult>(SignalREvents.JoinRoom, room.Id);
        Assert.Single(tracker.GetConnections(owner.Auth.User.Id, room.Id));
        await socket.StopAsync();
        await tracker.Disconnected.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(tracker.GetConnections(owner.Auth.User.Id, room.Id));
    }

    private sealed class RecordingTracker : IConnectionTracker
    {
        private readonly ConnectionTracker _inner = new();
        public TaskCompletionSource Disconnected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IDisposable> LockRoomAsync(Guid roomId, CancellationToken cancellationToken = default) => _inner.LockRoomAsync(roomId, cancellationToken);
        public void Track(Guid userId, Guid roomId, string connectionId) => _inner.Track(userId, roomId, connectionId);
        public void Untrack(Guid userId, Guid roomId, string connectionId) => _inner.Untrack(userId, roomId, connectionId);
        public IReadOnlyList<string> GetConnections(Guid userId, Guid roomId) => _inner.GetConnections(userId, roomId);
        public void RemoveConnection(string connectionId)
        {
            _inner.RemoveConnection(connectionId);
            Disconnected.TrySetResult();
        }
    }
}
