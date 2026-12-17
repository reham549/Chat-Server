using Microsoft.EntityFrameworkCore;
using ReliableChatServer.DTOs.Messages;

namespace ReliableChatServer.IntegrationTests;

[Collection("PostgreSQL")]
public sealed class ConcurrentOrderingTests(PostgresFixture fixture)
{
    // Every full suite run repeats the required 50-sender scenario twenty times, including in CI.
    public static IEnumerable<object[]> Iterations => Enumerable.Range(1, 20).Select(iteration => new object[] { iteration });

    [Theory]
    [MemberData(nameof(Iterations))]
    public async Task Fifty_parallel_senders_produce_exactly_contiguous_sequences(int iteration)
    {
        const int senders = 50;
        var (owner, room) = await ReliabilityTestData.CreateRoomAsync(fixture);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var tasks = Enumerable.Range(1, senders).Select(async sender =>
        {
            await using var database = fixture.CreateDbContext();
            await start.Task.WaitAsync(deadline.Token);
            return await ReliabilityTestData.Service(database).SendAsync(owner.Id,
                new SendMessageRequest(room.Id, Guid.NewGuid(), $"Run {iteration}, sender {sender}"), deadline.Token);
        }).ToArray();
        start.SetResult();
        var acknowledgments = await Task.WhenAll(tasks).WaitAsync(deadline.Token);
        await using var verification = fixture.CreateDbContext();
        var messages = await verification.Messages.Where(x => x.RoomId == room.Id)
            .OrderBy(x => x.SequenceNumber).ToListAsync(deadline.Token);
        var expected = Enumerable.Range(1, senders).Select(x => (long)x).ToArray();
        Assert.Equal(expected, messages.Select(x => x.SequenceNumber));
        Assert.Equal(expected, acknowledgments.Select(x => x.SequenceNumber).Order());
        Assert.Equal(senders, acknowledgments.Select(x => x.MessageId).Distinct().Count());
        Assert.All(acknowledgments, ack => Assert.False(ack.Duplicate));
        Assert.Equal(senders, (await verification.Rooms.SingleAsync(x => x.Id == room.Id, deadline.Token)).LastSequenceNumber);
    }
}
