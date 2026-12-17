using Microsoft.AspNetCore.SignalR.Client;
using System.Collections.Concurrent;

namespace ReliableChatServer.DemoClient;

public sealed record ClientMessage(
Guid MessageId,
Guid RoomId,
Guid SenderId,
string SenderUsername,
long SequenceNumber,
Guid ClientMessageId,
string Content,
DateTime CreatedAt
);

public sealed record CatchUpPage(
IReadOnlyList<ClientMessage> Messages,
bool HasMore
);

public sealed class ReliableChatClient : IAsyncDisposable
{
private sealed class RoomState
{
public long LastProcessedSequence { get; set; }

    public SortedDictionary<long, ClientMessage> Buffer { get; } = new();

    public SemaphoreSlim Gate { get; } = new(1, 1);

    public bool Recovering { get; set; }
}

private readonly HubConnection connection;

private readonly ConcurrentDictionary<Guid, RoomState> rooms = new();

public event Action<ClientMessage>? MessageReceived;

public event Action<Exception?>? ConnectionClosed;

public ReliableChatClient(string hubUrl, string accessToken)
{
    connection = new HubConnectionBuilder()
        .WithUrl(hubUrl, options =>
        {
            options.AccessTokenProvider = () =>
                Task.FromResult<string?>(accessToken);
        })
        .WithAutomaticReconnect()
        .Build();

    connection.On<ClientMessage>(
        "ReceiveMessage",
        HandleLiveMessageAsync);

    connection.Reconnected += async _ =>
    {
        await RecoverAllRoomsAsync();
    };

    connection.Closed += exception =>
    {
        ConnectionClosed?.Invoke(exception);
        return Task.CompletedTask;
    };
}

public async Task StartAsync(CancellationToken ct = default)
{
    await connection.StartAsync(ct);
}

public async Task JoinRoomAsync(
    Guid roomId,
    CancellationToken ct = default)
{
    var state = rooms.GetOrAdd(
        roomId,
        _ => new RoomState());

    await connection.InvokeAsync(
        "JoinRoom",
        roomId,
        ct);

    await RecoverRoomAsync(roomId, state, ct);
}

private async Task HandleLiveMessageAsync(ClientMessage message)
{
    if (!rooms.TryGetValue(message.RoomId, out var state))
        return;

    var shouldRecover = false;

    await state.Gate.WaitAsync();

    try
    {
        if (message.SequenceNumber <= state.LastProcessedSequence)
            return;

        state.Buffer.TryAdd(message.SequenceNumber, message);

        DrainBuffer(state);

        shouldRecover =
            state.Buffer.Count > 0 && !state.Recovering;
    }
    finally
    {
        state.Gate.Release();
    }

    if (shouldRecover)
        await RecoverRoomAsync(message.RoomId, state);
}

private void DrainBuffer(RoomState state)
{
    while (state.Buffer.TryGetValue(
        state.LastProcessedSequence + 1,
        out var message))
    {
        state.Buffer.Remove(message.SequenceNumber);

        state.LastProcessedSequence = message.SequenceNumber;

        MessageReceived?.Invoke(message);
    }
}

private async Task RecoverAllRoomsAsync()
{
    foreach (var entry in rooms)
    {
        await RecoverRoomAsync(entry.Key, entry.Value);
    }
}

private async Task RecoverRoomAsync(
    Guid roomId,
    RoomState state,
    CancellationToken ct = default)
{
    await state.Gate.WaitAsync(ct);

    try
    {
        if (state.Recovering)
            return;

        state.Recovering = true;
    }
    finally
    {
        state.Gate.Release();
    }

    try
    {
        while (true)
        {
            long lastSequence;

            await state.Gate.WaitAsync(ct);

            try
            {
                lastSequence = state.LastProcessedSequence;
            }
            finally
            {
                state.Gate.Release();
            }

            var page = await connection.InvokeAsync<CatchUpPage>(
                "Reconnect",
                roomId,
                lastSequence,
                ct);

            await state.Gate.WaitAsync(ct);

            try
            {
                foreach (var message in page.Messages)
                {
                    if (message.SequenceNumber > state.LastProcessedSequence){
                        state.Buffer.TryAdd(
                            message.SequenceNumber,
                            message);
                    }
                }

                DrainBuffer(state);
            }
            finally
            {
                state.Gate.Release();
            }

            if (!page.HasMore)
                break;
        }
    }
    finally
    {
        await state.Gate.WaitAsync();

        try
        {
            state.Recovering = false;
        }
        finally
        {
            state.Gate.Release();
        }
    }
}

public async Task StopAsync()
{
    await connection.StopAsync();
}

public async ValueTask DisposeAsync()
{
    await connection.DisposeAsync();

    foreach (var room in rooms.Values)
    {
        room.Gate.Dispose();
    }
}
}