using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ReliableChatServer.Constants;
using ReliableChatServer.DTOs.Messages;
using ReliableChatServer.Exceptions;
using ReliableChatServer.Services.Interfaces;

namespace ReliableChatServer.IntegrationTests;

[Collection("PostgreSQL")]
public sealed class HubErrorCodeTests(PostgresFixture fixture)
{
    [Theory]
    [InlineData(HubErrorCodes.Forbidden)]
    [InlineData(HubErrorCodes.NotFound)]
    [InlineData(HubErrorCodes.Conflict)]
    [InlineData(HubErrorCodes.ValidationFailed)]
    [InlineData(HubErrorCodes.InternalError)]
    public async Task Service_failures_have_stable_codes_and_hide_internal_details(string code)
    {
        using var user = await TestUser.RegisterAsync(fixture);
        await using var app = fixture.Application.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IMessageService>();
            services.AddScoped<IMessageService>(_ => new FailingMessageService(code));
        }));
        await using var socket = HubTestClient.Create(app, user.Auth.AccessToken);
        await socket.StartAsync();
        var error = await Assert.ThrowsAsync<HubException>(() => socket.InvokeAsync<SendAck>(SignalREvents.SendMessage,
            new SendMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Valid")));
        Assert.EndsWith("HubException: " + code, error.Message);
        Assert.DoesNotContain("private failure detail", error.Message);
    }

    private sealed class FailingMessageService(string code) : IMessageService
    {
        public Task<SendAck> SendAsync(Guid userId, SendMessageRequest request, CancellationToken cancellationToken = default) =>
            Task.FromException<SendAck>(code switch
            {
                HubErrorCodes.Forbidden => new ForbiddenException("private failure detail"),
                HubErrorCodes.NotFound => new NotFoundException("private failure detail"),
                HubErrorCodes.Conflict => new ConflictException("private failure detail"),
                HubErrorCodes.ValidationFailed => new ValidationException(new Dictionary<string, string[]>()),
                _ => new InvalidOperationException("private failure detail")
            });
        public Task<MessageDto> GetMessageAsync(Guid userId, Guid messageId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<MessageDto>> GetHistoryAsync(Guid roomId, Guid userId, long afterSequence = 0,
            int? limit = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
