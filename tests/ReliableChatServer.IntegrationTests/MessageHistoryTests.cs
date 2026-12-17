using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ReliableChatServer.Constants;
using ReliableChatServer.DTOs.Messages;
using ReliableChatServer.DTOs.Rooms;
using ReliableChatServer.Models;
using ReliableChatServer.Options;

namespace ReliableChatServer.IntegrationTests;

[Collection("PostgreSQL")]
public sealed class MessageHistoryTests(PostgresFixture fixture)
{
    [Fact]
    public async Task History_is_member_only_and_uses_exclusive_ordered_cursor()
    {
        using var owner = await TestUser.RegisterAsync(fixture);
        using var outsider = await TestUser.RegisterAsync(fixture);
        var response = await owner.Client.PostAsJsonAsync("/api/rooms", new { Name = "History" });
        var room = (await response.Content.ReadFromJsonAsync<RoomResponse>())!;
        await using var sender = HubTestClient.Create(fixture.Application, owner.Auth.AccessToken);
        await sender.StartAsync();
        for (var i = 0; i < 3; i++)
            await sender.InvokeAsync<SendAck>(SignalREvents.SendMessage, new SendMessageRequest(room.Id, Guid.NewGuid(), $"Message {i + 1}"));
        var path = $"/api/rooms/{room.Id}/messages";
        var first = (await owner.Client.GetFromJsonAsync<MessageDto[]>(path + "?afterSequence=0&limit=2"))!;
        Assert.Equal(new long[] { 1, 2 }, first.Select(x => x.SequenceNumber));
        var last = Assert.Single((await owner.Client.GetFromJsonAsync<MessageDto[]>(path + "?afterSequence=2&limit=2"))!);
        Assert.Equal(3, last.SequenceNumber);
        Assert.Equal(owner.Auth.User.Username, last.SenderUsername);
        Assert.Empty((await owner.Client.GetFromJsonAsync<MessageDto[]>(path + "?afterSequence=3"))!);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.Client.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.Client.GetAsync(path)).StatusCode);
        foreach (var query in new[] { "?afterSequence=-1", "?limit=0", "?limit=-1", "?limit=abc" })
            Assert.Equal(HttpStatusCode.BadRequest, (await owner.Client.GetAsync(path + query)).StatusCode);
    }

    [Fact]
    public async Task History_caps_requested_pages_and_keeps_other_rooms_out()
    {
        using var owner = await TestUser.RegisterAsync(fixture);
        var response = await owner.Client.PostAsJsonAsync("/api/rooms", new { Name = "Page cap" });
        var room = (await response.Content.ReadFromJsonAsync<RoomResponse>())!;
        var options = fixture.Application.Services.GetRequiredService<IOptions<ChatOptions>>().Value;
        await using var database = fixture.CreateDbContext();
        database.Messages.AddRange(Enumerable.Range(1, options.MaxPageSize + 1).Select(sequence => new Message
        {
            RoomId = room.Id, SenderId = owner.Auth.User.Id, ClientMessageId = Guid.NewGuid(),
            SequenceNumber = sequence, Content = "Page item"
        }));
        await database.SaveChangesAsync();
        var path = $"/api/rooms/{room.Id}/messages";
        var capped = (await owner.Client.GetFromJsonAsync<MessageDto[]>(path + "?limit=2147483647"))!;
        Assert.Equal(options.MaxPageSize, capped.Length);
        Assert.All(capped, message => Assert.Equal(room.Id, message.RoomId));
        Assert.Equal(options.PageSize, (await owner.Client.GetFromJsonAsync<MessageDto[]>(path))!.Length);
        var tail = Assert.Single((await owner.Client.GetFromJsonAsync<MessageDto[]>(path + "?afterSequence=" + options.MaxPageSize))!);
        Assert.Equal(options.MaxPageSize + 1, tail.SequenceNumber);
    }
}
