using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using ReliableChatServer.DTOs.Messages;

namespace ReliableChatServer.IntegrationTests;

[Collection("PostgreSQL")]
public sealed class ConcurrentRetryTests(PostgresFixture fixture)
{
    [Fact]
    public async Task Simultaneous_retries_that_all_miss_lookup_return_one_winner_and_leave_no_gap()
    {
        const int callers = 50;
        var (owner, room) = await ReliabilityTestData.CreateRoomAsync(fixture);
        var request = new SendMessageRequest(room.Id, Guid.NewGuid(), "Concurrent retries");
        var barrier = new BeforeCounterBarrier(callers);
        var acknowledgments = await Task.WhenAll(Enumerable.Range(0, callers).Select(async _ =>
        {
            await using var database = ReliabilityTestData.Context(fixture, barrier);
            return await ReliabilityTestData.Service(database).SendAsync(owner.Id, request);
        })).WaitAsync(TimeSpan.FromSeconds(60));
        var original = Assert.Single(acknowledgments, x => !x.Duplicate);
        Assert.All(acknowledgments, ack => Assert.Equal(original with { Duplicate = ack.Duplicate }, ack));
        Assert.Equal(callers - 1, acknowledgments.Count(x => x.Duplicate));
        await using var verification = fixture.CreateDbContext();
        Assert.Single(await verification.Messages.Where(x => x.RoomId == room.Id).ToListAsync());
        Assert.Equal(1, (await verification.Rooms.SingleAsync(x => x.Id == room.Id)).LastSequenceNumber);
        var next = await ReliabilityTestData.Service(verification).SendAsync(owner.Id, request with { ClientMessageId = Guid.NewGuid() });
        Assert.Equal(2, next.SequenceNumber);
    }

    [Fact]
    public async Task Other_unique_violations_are_not_misreported_as_duplicate_success()
    {
        var (owner, room) = await ReliabilityTestData.CreateRoomAsync(fixture);
        await using var database = fixture.CreateDbContext();
        var service = ReliabilityTestData.Service(database);
        await service.SendAsync(owner.Id, new(room.Id, Guid.NewGuid(), "Original"));
        // Deliberately inconsistent fixture state forces a sequence-index violation, not a retry-index violation.
        await database.Rooms.Where(x => x.Id == room.Id).ExecuteUpdateAsync(setters => setters.SetProperty(x => x.LastSequenceNumber, 0L));
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => service.SendAsync(owner.Id,
            new(room.Id, Guid.NewGuid(), "Distinct message")));
        var postgres = Assert.IsType<PostgresException>(exception.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, postgres.SqlState);
        Assert.Equal("IX_Messages_RoomId_SequenceNumber", postgres.ConstraintName);
    }

    private sealed class BeforeCounterBarrier(int participants) : DbCommandInterceptor
    {
        private int _arrived;
        private readonly TaskCompletionSource _allArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("UPDATE \"Rooms\"", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref _arrived) == participants)
                    _allArrived.TrySetResult();
                await _allArrived.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            }
            return result;
        }
    }
}
