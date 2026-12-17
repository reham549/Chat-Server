using System.Data.Common;
using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ReliableChatServer.Constants;
using ReliableChatServer.DTOs.Messages;
using ReliableChatServer.DTOs.Rooms;

namespace ReliableChatServer.IntegrationTests;

[Collection("PostgreSQL")]
public sealed class MessageFaultTests(PostgresFixture fixture)
{
    [Fact]
    public async Task Discarded_ACK_can_be_retried_without_saving_another_message()
    {
        using var user = await TestUser.RegisterAsync(fixture);
        var create = await user.Client.PostAsJsonAsync("/api/rooms", new { Name = "Lost ACK" });
        var room = (await create.Content.ReadFromJsonAsync<RoomResponse>())!;
        await using var socket = HubTestClient.Create(fixture.Application, user.Auth.AccessToken);
        await socket.StartAsync();
        var request = new SendMessageRequest(room.Id, Guid.NewGuid(), "Logical message");
        // Deliberately discard the original method result, as a client simulating a lost ACK would.
        await socket.InvokeAsync<SendAck>(SignalREvents.SendMessage, request);
        await using var database = fixture.CreateDbContext();
        var stored = await database.Messages.SingleAsync(x => x.RoomId == room.Id);
        var retry = await socket.InvokeAsync<SendAck>(SignalREvents.SendMessage, request);
        Assert.Equal(new SendAck(stored.Id, stored.SequenceNumber, stored.CreatedAt, true), retry);
        Assert.Equal(1, await database.Messages.CountAsync(x => x.RoomId == room.Id));
        Assert.Equal(1, (await database.Rooms.SingleAsync(x => x.Id == room.Id)).LastSequenceNumber);
    }

    [Fact]
    public async Task Injected_failure_immediately_before_commit_leaves_no_message_or_sequence_gap()
    {
        var (owner, room) = await ReliabilityTestData.CreateRoomAsync(fixture);
        await using (var failing = ReliabilityTestData.Context(fixture, new FailBeforeCommit()))
        {
            await Assert.ThrowsAsync<InjectedCommitFailure>(() => ReliabilityTestData.Service(failing)
                .SendAsync(owner.Id, new(room.Id, Guid.NewGuid(), "Never committed")));
        }
        await using var verification = fixture.CreateDbContext();
        Assert.False(await verification.Messages.AnyAsync(x => x.RoomId == room.Id));
        Assert.Equal(0, (await verification.Rooms.SingleAsync(x => x.Id == room.Id)).LastSequenceNumber);
        var next = await ReliabilityTestData.Service(verification).SendAsync(owner.Id,
            new(room.Id, Guid.NewGuid(), "Committed after failure"));
        Assert.Equal(1, next.SequenceNumber);
        await using var independent = fixture.CreateDbContext();
        Assert.Equal(next.MessageId, (await independent.Messages.SingleAsync(x => x.RoomId == room.Id)).Id);
        Assert.Equal(1, (await independent.Rooms.SingleAsync(x => x.Id == room.Id)).LastSequenceNumber);
    }

    [Fact]
    public async Task Retry_heals_a_commit_that_never_reached_the_broadcast_step()
    {
        using var user = await TestUser.RegisterAsync(fixture);
        var create = await user.Client.PostAsJsonAsync("/api/rooms", new { Name = "Commit without broadcast" });
        var room = (await create.Content.ReadFromJsonAsync<RoomResponse>())!;
        await using var socket = HubTestClient.Create(fixture.Application, user.Auth.AccessToken);
        var received = new TaskCompletionSource<MessageDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = socket.On<MessageDto>(SignalREvents.ReceiveMessage, message => received.TrySetResult(message));
        await socket.StartAsync();
        await socket.InvokeAsync<JoinRoomResult>(SignalREvents.JoinRoom, room.Id);
        var request = new SendMessageRequest(room.Id, Guid.NewGuid(), "Recover this saved message");
        // Invoke only the real persistence service, simulating a crash before the hub broadcast.
        await using var database = fixture.CreateDbContext();
        var committed = await ReliabilityTestData.Service(database).SendAsync(user.Auth.User.Id, request);
        var retry = await socket.InvokeAsync<SendAck>(SignalREvents.SendMessage, request);
        var delivered = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(committed with { Duplicate = true }, retry);
        Assert.Equal(committed.MessageId, delivered.MessageId);
        Assert.Equal(request.Content, delivered.Content);
        Assert.Equal(1, await database.Messages.CountAsync(x => x.RoomId == room.Id));
    }

    private sealed class InjectedCommitFailure : Exception;

    private sealed class FailBeforeCommit : DbTransactionInterceptor
    {
        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            throw new InjectedCommitFailure();
        }
    }
}
