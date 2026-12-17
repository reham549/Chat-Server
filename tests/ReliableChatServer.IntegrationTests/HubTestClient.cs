using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.Mvc.Testing;
using ReliableChatServer.Constants;

namespace ReliableChatServer.IntegrationTests;

internal static class HubTestClient
{
    public static HubConnection Create(WebApplicationFactory<Program> application, string? token)
    {
        var url = "http://localhost" + SignalREvents.HubPath;
        if (token is not null)
            url += "?access_token=" + Uri.EscapeDataString(token);
        return new HubConnectionBuilder().WithUrl(url, options =>
        {
            options.Transports = HttpTransportType.WebSockets;
            options.SkipNegotiation = true;
            options.WebSocketFactory = async (context, cancellation) =>
                await application.Server.CreateWebSocketClient().ConnectAsync(context.Uri, cancellation);
        }).Build();
    }
}
