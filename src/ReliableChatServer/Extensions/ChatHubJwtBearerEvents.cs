using Microsoft.AspNetCore.Authentication.JwtBearer;
using ReliableChatServer.Constants;

namespace ReliableChatServer.Extensions;

public static class ChatHubJwtBearerEvents
{
public static JwtBearerEvents Create()
{
return new JwtBearerEvents
{
OnMessageReceived = context =>
{
var token = context.Request.Query["access_token"];

            if (!string.IsNullOrEmpty(token) &&
                context.HttpContext.Request.Path.StartsWithSegments(SignalREvents.HubPath))
            {
                context.Token = token;
            }

            return Task.CompletedTask;
        }
    };
}
}
