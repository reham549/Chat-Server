using ReliableChatServer.Extensions;
using System.Diagnostics;
using System.Text;
using FluentValidation;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using ReliableChatServer.Data;
using ReliableChatServer.Health;
using ReliableChatServer.Middleware;
using ReliableChatServer.Options;
using ReliableChatServer.Services.Implementations;
using ReliableChatServer.Services.Interfaces;
using ReliableChatServer.Constants;
using ReliableChatServer.Hubs;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");

if (string.IsNullOrWhiteSpace(connectionString))
throw new InvalidOperationException(
"ConnectionStrings:DefaultConnection is required. Configure user-secrets or ConnectionStrings__DefaultConnection.");

builder.Services.AddDbContext<AppDbContext>(
options => options.UseNpgsql(connectionString));

// JWT Options
var jwtOptions = builder.Configuration
.GetSection(JwtOptions.SectionName)
.Get<JwtOptions>() ?? new JwtOptions();

if (string.IsNullOrWhiteSpace(jwtOptions.SigningKey) ||
Encoding.UTF8.GetByteCount(jwtOptions.SigningKey) < 32)
{
throw new InvalidOperationException(
"JWT SigningKey must contain at least 32 bytes. Configure it using user-secrets or environment variables.");
}

if (string.IsNullOrWhiteSpace(jwtOptions.Issuer) ||
string.IsNullOrWhiteSpace(jwtOptions.Audience) ||
jwtOptions.ExpiryMinutes <= 0)
{
throw new InvalidOperationException("JWT configuration is invalid.");
}

builder.Services.Configure<JwtOptions>(
builder.Configuration.GetSection(JwtOptions.SectionName));

// Token Service
builder.Services.AddScoped<ITokenService, TokenService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IPasswordHasher<ReliableChatServer.Models.User>,
    PasswordHasher<ReliableChatServer.Models.User>>();

// Authentication
builder.Services.AddScoped<IRoomService, RoomService>();
builder.Services.AddScoped<IRoomAccessService, RoomAccessService>();
builder.Services.AddScoped<IMessageService, MessageService>();
builder.Services.AddScoped<ISyncService, SyncService>();
builder.Services
.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
.AddJwtBearer(options =>
{
options.TokenValidationParameters = new TokenValidationParameters
{
ValidateIssuer = true,
ValidIssuer = jwtOptions.Issuer,

        ValidateAudience = true,
        ValidAudience = jwtOptions.Audience,

        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,

        IssuerSigningKey = new SymmetricSecurityKey(
            Encoding.UTF8.GetBytes(jwtOptions.SigningKey)),

        ClockSkew = TimeSpan.FromSeconds(30)
    };
    options.Events = ChatHubJwtBearerEvents.Create();
});
builder.Services.AddAuthorization();

builder.Services.AddControllers();
builder.Services.AddSignalR();
builder.Services.AddSingleton<IConnectionTracker, ConnectionTracker>();
builder.Services.AddOptions<ChatOptions>().BindConfiguration(ChatOptions.SectionName)
    .Validate(options => options.MaxMessageLength > 0 && options.MaxMessageLength <= StorageLimits.MessageContent,
        "Chat:MaxMessageLength must be positive and no greater than the schema content limit.")
    .Validate(options => options.PageSize > 0 && options.MaxPageSize > 0 && options.PageSize <= options.MaxPageSize,
        "Chat page sizes must be positive and PageSize must not exceed MaxPageSize.")
    .ValidateOnStart();
builder.Services.AddProblemDetails();

builder.Services.AddValidatorsFromAssemblyContaining<AppDbContext>();

builder.Services.AddHealthChecks()
.AddCheck<DatabaseHealthCheck>("postgresql");

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
await using var scope = app.Services.CreateAsyncScope();
var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
await database.Database.MigrateAsync();
}

app.Use(async (context, next) =>
{
var timer = Stopwatch.StartNew();

using var logScope = app.Logger.BeginScope(
    new Dictionary<string, object?>
    {
        ["TraceId"] = context.TraceIdentifier
    });

try
{
    await next(context);
}
finally
{
    app.Logger.LogInformation(
        "HTTP {Method} {Path} responded {StatusCode} in {ElapsedMs} ms",
        context.Request.Method,
        context.Request.Path.Value,
        context.Response.StatusCode,
        timer.ElapsedMilliseconds);
}
});

app.UseMiddleware<ExceptionHandlingMiddleware>();

app.UseStatusCodePages();

app.UseAuthentication();

app.UseAuthorization();

app.MapControllers();
app.MapHub<ChatHub>(SignalREvents.HubPath);

app.MapHealthChecks("/health");

await app.RunAsync();

public partial class Program;
