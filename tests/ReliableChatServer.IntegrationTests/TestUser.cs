using System.Net.Http.Headers;
using System.Net.Http.Json;
using ReliableChatServer.DTOs.Auth;

namespace ReliableChatServer.IntegrationTests;

public sealed record TestUser(HttpClient Client, AuthResponse Auth, string Password) : IDisposable
{
    public static async Task<TestUser> RegisterAsync(PostgresFixture fixture)
    {
        var client = fixture.Application.CreateClient();
        var suffix = Guid.NewGuid().ToString("N");
        const string password = "Test-password-2026!";
        var response = await client.PostAsJsonAsync("/api/auth/register", new
        {
            Username = "user_" + suffix, Email = suffix + "@example.test", Password = password
        });
        response.EnsureSuccessStatusCode();
        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return new TestUser(client, auth, password);
    }

    public void Dispose() => Client.Dispose();
}
