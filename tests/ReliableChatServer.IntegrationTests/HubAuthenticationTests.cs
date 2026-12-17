using System.Net;
using Microsoft.AspNetCore.SignalR.Client;
using ReliableChatServer.Constants;

namespace ReliableChatServer.IntegrationTests;

[Collection("PostgreSQL")]
public sealed class HubAuthenticationTests(PostgresFixture fixture)
{
    [Fact]
    public async Task Real_websocket_accepts_query_token_but_REST_does_not()
    {
        using var user = await TestUser.RegisterAsync(fixture);
        await using var connection = HubTestClient.Create(fixture.Application, user.Auth.AccessToken);
        await connection.StartAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HubConnectionState.Connected, connection.State);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.Client.GetAsync(
            "/api/auth/me?access_token=" + Uri.EscapeDataString(user.Auth.AccessToken))).StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("invalid-token")]
    public async Task Missing_or_invalid_token_cannot_connect(string? token)
    {
        await using var connection = HubTestClient.Create(fixture.Application, token);
        await Assert.ThrowsAnyAsync<Exception>(() => connection.StartAsync().WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(HubConnectionState.Disconnected, connection.State);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.Client.PostAsync(
            SignalREvents.HubPath + "/negotiate?negotiateVersion=1", null)).StatusCode);
    }
}
