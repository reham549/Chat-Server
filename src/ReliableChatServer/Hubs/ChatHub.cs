using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ReliableChatServer.Constants;
using ReliableChatServer.Data;
using ReliableChatServer.DTOs.Messages;
using ReliableChatServer.Extensions;
using ReliableChatServer.Services.Interfaces;
using Microsoft.Extensions.Options;
using ReliableChatServer.Options;
using ReliableChatServer.Exceptions;

namespace ReliableChatServer.Hubs;

[Authorize]
public sealed class ChatHub(AppDbContext database, IRoomAccessService access, IConnectionTracker tracker,
    IMessageService messages, ISyncService sync, IOptions<ChatOptions> options, ILogger<ChatHub> logger) : Hub<IChatClient>
{
    [HubMethodName(SignalREvents.JoinRoom)]
    public Task<JoinRoomResult> JoinRoom(Guid roomId) => HubErrors.ExecuteAsync(() => SubscribeAsync(roomId), logger);

    private async Task<JoinRoomResult> SubscribeAsync(Guid roomId)
    {
        var userId = Context.User!.GetUserId();
        await access.EnsureMemberAsync(roomId, userId, Context.ConnectionAborted);
        using var roomLock = await tracker.LockRoomAsync(roomId, Context.ConnectionAborted);
        // Recheck under the same gate used by membership removal, closing the join/removal race.
        await access.EnsureMemberAsync(roomId, userId, Context.ConnectionAborted);
        await Groups.AddToGroupAsync(Context.ConnectionId, SignalREvents.GroupName(roomId), Context.ConnectionAborted);
        tracker.Track(userId, roomId, Context.ConnectionId);
        var lastSequence = await database.Rooms.Where(x => x.Id == roomId)
            .Select(x => x.LastSequenceNumber).SingleAsync(Context.ConnectionAborted);
        return new JoinRoomResult(lastSequence);
    }

    [HubMethodName(SignalREvents.Reconnect)]
    public Task<CatchUpPage> Reconnect(Guid roomId, long lastSequence) => HubErrors.ExecuteAsync(async () =>
    {
        if (lastSequence < 0)
            throw new ValidationException(new Dictionary<string, string[]> { ["LastSequence"] = ["Must be non-negative."] });
        // Subscribe before querying: messages committed during catch-up arrive live, in history, or both.
        await SubscribeAsync(roomId);
        return await sync.GetMissedMessagesAsync(roomId, Context.User!.GetUserId(), lastSequence,
            options.Value.PageSize, Context.ConnectionAborted);
    }, logger);

    [HubMethodName(SignalREvents.LeaveRoom)]
    public async Task LeaveRoom(Guid roomId)
    {
        await HubErrors.ExecuteAsync(async () =>
        {
            var userId = Context.User!.GetUserId();
            if (!tracker.GetConnections(userId, roomId).Contains(Context.ConnectionId))
                return true;
            using var roomLock = await tracker.LockRoomAsync(roomId, Context.ConnectionAborted);
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, SignalREvents.GroupName(roomId), Context.ConnectionAborted);
            tracker.Untrack(userId, roomId, Context.ConnectionId);
            return true;
        }, logger);
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        tracker.RemoveConnection(Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }

    [HubMethodName(SignalREvents.SendMessage)]
    public Task<SendAck> SendMessage(SendMessageRequest? request) => HubErrors.ExecuteAsync(async () =>
    {
        if (request is null || request.RoomId == Guid.Empty || request.ClientMessageId == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.Content) || request.Content.Length > options.Value.MaxMessageLength)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["Message"] = ["Room and client message IDs are required; content must be non-empty and within the configured limit."]
            });
        var userId = Context.User!.GetUserId();
        var ack = await messages.SendAsync(userId, request, Context.ConnectionAborted);
        try
        {
            // Always reload and broadcast the stored row, including duplicate retries.
            // Everything after durable save is best effort; a failed push must not suppress its ACK.
            var message = await messages.GetMessageAsync(userId, ack.MessageId, Context.ConnectionAborted);
            await Clients.Group(SignalREvents.GroupName(request.RoomId)).ReceiveMessage(message);
        }
        catch (Exception exception)
        {
            // Persistence succeeded. A failed live push must not turn a durable save into a failed ACK.
            logger.LogWarning(exception, "Live broadcast failed for saved message {MessageId}", ack.MessageId);
        }
        return ack;
    }, logger);
}
