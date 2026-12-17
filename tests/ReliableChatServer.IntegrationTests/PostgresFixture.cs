using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using ReliableChatServer.Data;
using Testcontainers.PostgreSql;

namespace ReliableChatServer.IntegrationTests;

public sealed class ChatApplicationFactory(string connectionString, string environment = "Development")
    : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.UseSetting("ConnectionStrings:DefaultConnection", connectionString);
        builder.UseSetting("Jwt:SigningKey", "Integration-test-signing-key-only-at-least-32-bytes");
        builder.UseSetting("Jwt:Issuer", "ReliableChatTests");
        builder.UseSetting("Jwt:Audience", "ReliableChatTestClients");
    }
}

public sealed class PostgresFixture : IAsyncLifetime
{
    // Keep this image aligned with docker-compose.yml.
    public PostgreSqlContainer Database { get; } = new PostgreSqlBuilder("postgres:17.7-alpine")
        .WithDatabase("reliablechat_tests")
        .WithUsername("reliablechat")
        .WithPassword("testcontainers-only-password")
        .Build();

    public ChatApplicationFactory Application { get; private set; } = null!;
    public HttpClient Client { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await Database.StartAsync();
        Application = new ChatApplicationFactory(Database.GetConnectionString());
        Client = Application.CreateClient();
    }

    public AppDbContext CreateDbContext() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseNpgsql(Database.GetConnectionString()).Options);

    public async Task DisposeAsync()
    {
        Client?.Dispose();
        if (Application is not null)
            await Application.DisposeAsync();
        await Database.DisposeAsync();
    }
}

[CollectionDefinition("PostgreSQL")]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>;
