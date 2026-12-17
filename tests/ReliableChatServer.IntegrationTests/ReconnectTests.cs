using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ReliableChatServer.Constants;
using ReliableChatServer.DTOs.Messages;
using ReliableChatServer.DTOs.Rooms;
using ReliableChatServer.Services.Implementations;
using ReliableChatServer.Services.Interfaces;

namespace ReliableChatServer.IntegrationTests;

[Collection("PostgreSQL")]
public sealed class ReconnectTests(PostgresFixture fixture)
{
    [Fact]
    public async Task Reconnect_pages_after_the_cursor_until_backlog_is_exhausted_and_rejoin_is_idempotent()
    {
        using var user = await TestUser.RegisterAsync(fixture);
        var room = await SeedMessagesAsync(user, 5);
        await using var app = fixture.Application.WithWebHostBuilder(builder => builder.UseSetting("Chat:PageSize", "2"));
        await using var socket = HubTestClient.Create(app, user.Auth.AccessToken);
        await socket.StartAsync();
        var first = await socket.InvokeAsync<CatchUpPage>(SignalREvents.Reconnect, room.Id, 0L);
        Assert.Equal(new long[] { 1, 2 }, first.Messages.Select(x => x.SequenceNumber));
        Assert.True(first.HasMore);
        var second = await socket.InvokeAsync<CatchUpPage>(SignalREvents.Reconnect, room.Id, 2L);
        Assert.Equal(new long[] { 3, 4 }, second.Messages.Select(x => x.SequenceNumber));
        Assert.True(second.HasMore);
        var last = await socket.InvokeAsync<CatchUpPage>(SignalREvents.Reconnect, room.Id, 4L);
        Assert.Equal(5, Assert.Single(last.Messages).SequenceNumber);
        Assert.False(last.HasMore);
        foreach (var cursor in new[] { 5L, long.MaxValue })
        {
            var empty = await socket.InvokeAsync<CatchUpPage>(SignalREvents.Reconnect, room.Id, cursor);
            Assert.Empty(empty.Messages);
            Assert.False(empty.HasMore);
        }
        var repeated = await socket.InvokeAsync<CatchUpPage>(SignalREvents.Reconnect, room.Id, 0L);
        Assert.Equal(first.Messages, repeated.Messages);
        Assert.Single(app.Services.GetRequiredService<IConnectionTracker>().GetConnections(user.Auth.User.Id, room.Id));
    }

    [Fact]
    public async Task Reconnect_rejects_non_members_negative_cursors_and_missing_rooms_with_stable_codes()
    {
        using var member = await TestUser.RegisterAsync(fixture);
        using var outsider = await TestUser.RegisterAsync(fixture);
        var room = await SeedMessagesAsync(member, 0);
        await using var memberSocket = HubTestClient.Create(fixture.Application, member.Auth.AccessToken);
        await using var outsiderSocket = HubTestClient.Create(fixture.Application, outsider.Auth.AccessToken);
        await memberSocket.StartAsync();
        await outsiderSocket.StartAsync();
        Assert.Contains(HubErrorCodes.Forbidden, (await Assert.ThrowsAsync<HubException>(() =>
            outsiderSocket.InvokeAsync<CatchUpPage>(SignalREvents.Reconnect, room.Id, 0L))).Message);
        Assert.Contains(HubErrorCodes.ValidationFailed, (await Assert.ThrowsAsync<HubException>(() =>
            memberSocket.InvokeAsync<CatchUpPage>(SignalREvents.Reconnect, room.Id, -1L))).Message);
        Assert.Contains(HubErrorCodes.NotFound, (await Assert.ThrowsAsync<HubException>(() =>
            memberSocket.InvokeAsync<CatchUpPage>(SignalREvents.Reconnect, Guid.NewGuid(), 0L))).Message);
        Assert.Empty(fixture.Application.Services.GetRequiredService<IConnectionTracker>()
            .GetConnections(outsider.Auth.User.Id, room.Id));
        var empty = await memberSocket.InvokeAsync<CatchUpPage>(SignalREvents.Reconnect, room.Id, 0L);
        Assert.Empty(empty.Messages);
        Assert.False(empty.HasMore);
    }

    [Fact]
    public async Task Reconnect_subscribes_before_query_so_a_concurrent_message_is_delivered_live_and_recoverable()
    {
        using var user = await TestUser.RegisterAsync(fixture);
        var room = await SeedMessagesAsync(user, 2);
        var gate = new QueryGate();
        await using var app = fixture.Application.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Chat:PageSize", "1");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISyncService>();
                services.AddScoped<SyncService>();
                services.AddScoped<ISyncService>(provider => new GatedSyncService(
                    provider.GetRequiredService<SyncService>(), provider.GetRequiredService<IConnectionTracker>(), gate));
            });
        });
        await using var returning = HubTestClient.Create(app, user.Auth.AccessToken);
        await using var sender = HubTestClient.Create(app, user.Auth.AccessToken);
        var received = new TaskCompletionSource<MessageDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var conversation = new OrderedTestConversation();
        using var subscription = returning.On<MessageDto>(SignalREvents.ReceiveMessage, message =>
        {
            conversation.Receive(message);
            received.TrySetResult(message);
        });
        await returning.StartAsync();
        await sender.StartAsync();
        var pendingPage = returning.InvokeAsync<CatchUpPage>(SignalREvents.Reconnect, room.Id, 0L);
        CatchUpPage first;
        try
        {
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(gate.SubscribedBeforeQuery);
            var liveAck = await sender.InvokeAsync<SendAck>(SignalREvents.SendMessage,
                new SendMessageRequest(room.Id, Guid.NewGuid(), "Sent while catch-up is paused"));
            Assert.Equal(liveAck.MessageId, (await received.Task.WaitAsync(TimeSpan.FromSeconds(10))).MessageId);
        }
        finally
        {
            gate.Release.TrySetResult();
        }
        first = await pendingPage.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, Assert.Single(first.Messages).SequenceNumber);
        Assert.True(first.HasMore);
        foreach (var message in first.Messages) conversation.Receive(message);
        var second = await returning.InvokeAsync<CatchUpPage>(SignalREvents.Reconnect, room.Id, 1L);
        Assert.Equal(2, Assert.Single(second.Messages).SequenceNumber);
        Assert.True(second.HasMore);
        foreach (var message in second.Messages) conversation.Receive(message);
        var last = await returning.InvokeAsync<CatchUpPage>(SignalREvents.Reconnect, room.Id, 2L);
        Assert.Equal(3, Assert.Single(last.Messages).SequenceNumber);
        Assert.False(last.HasMore);
        foreach (var message in last.Messages) conversation.Receive(message);
        Assert.Equal(new long[] { 1, 2, 3 }, conversation.Messages.Select(x => x.SequenceNumber));
        Assert.Equal(4, conversation.Arrivals); // M3 arrived live and through catch-up, but was applied once.
    }

    private async Task<RoomResponse> SeedMessagesAsync(TestUser user, int count)
    {
        var create = await user.Client.PostAsJsonAsync("/api/rooms", new { Name = "Reconnect test" });
        create.EnsureSuccessStatusCode();
        var room = (await create.Content.ReadFromJsonAsync<RoomResponse>())!;
        await using var database = fixture.CreateDbContext();
        var service = ReliabilityTestData.Service(database);
        for (var sequence = 1; sequence <= count; sequence++)
            await service.SendAsync(user.Auth.User.Id, new(room.Id, Guid.NewGuid(), $"Message {sequence}"));
        return room;
    }

    private sealed class QueryGate
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool SubscribedBeforeQuery { get; set; }
    }

    private sealed class GatedSyncService(ISyncService inner, IConnectionTracker tracker, QueryGate gate) : ISyncService
    {
        public async Task<CatchUpPage> GetMissedMessagesAsync(Guid roomId, Guid userId, long lastSequence, int pageSize,
            CancellationToken cancellationToken = default)
        {
            gate.SubscribedBeforeQuery = tracker.GetConnections(userId, roomId).Count > 0;
            gate.Entered.TrySetResult();
            await gate.Release.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
            return await inner.GetMissedMessagesAsync(roomId, userId, lastSequence, pageSize, cancellationToken);
        }
    }
}
