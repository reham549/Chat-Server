using ReliableChatServer.Services.Implementations;

namespace ReliableChatServer.UnitTests;

public sealed class ConnectionTrackerTests
{
    [Fact]
    public void Tracks_multiple_connections_and_disconnect_removes_all_room_subscriptions()
    {
        var tracker = new ConnectionTracker();
        var user = Guid.NewGuid();
        var room = Guid.NewGuid();
        var otherRoom = Guid.NewGuid();
        tracker.Track(user, room, "one");
        tracker.Track(user, room, "two");
        tracker.Track(user, otherRoom, "one");
        tracker.RemoveConnection("one");
        Assert.Equal(["two"], tracker.GetConnections(user, room));
        Assert.Empty(tracker.GetConnections(user, otherRoom));
        tracker.Untrack(user, room, "two");
        Assert.Empty(tracker.GetConnections(user, room));
    }
}
