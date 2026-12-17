using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using ReliableChatServer.Models;
using ReliableChatServer.Options;
using ReliableChatServer.Services.Implementations;
using Xunit;

namespace ReliableChatServer.UnitTests;

public sealed class TokenServiceTests
{
private const string SigningKey =
"ReliableChatServer-Test-Key-2026-At-Least-32-Characters";

[Fact]
public void CreateToken_generates_valid_HS256_token_with_expected_claims()
{
    // Arrange
    var options = new JwtOptions
    {
        Issuer = "ReliableChatServer",
        Audience = "ReliableChatServerClient",
        SigningKey = SigningKey,
        ExpiryMinutes = 60
    };

    var user = new User
    {
        Id = Guid.NewGuid(),
        Username = "test_user",
        Email = "test@example.com",
        PasswordHash = "test-password-hash"
    };

    var service = new TokenService(Microsoft.Extensions.Options.Options.Create(options));

    // Act
    var (accessToken, expiresAt) = service.CreateToken(user);

    // Assert
    Assert.False(string.IsNullOrWhiteSpace(accessToken));

    var handler = new JwtSecurityTokenHandler();
    var jwt = handler.ReadJwtToken(accessToken);

    Assert.Equal(SecurityAlgorithms.HmacSha256, jwt.Header.Alg);
    Assert.Equal(options.Issuer, jwt.Issuer);
    Assert.Contains(options.Audience, jwt.Audiences);

    Assert.Equal(user.Id.ToString(),
        jwt.Claims.First(c => c.Type == JwtRegisteredClaimNames.Sub).Value);

    Assert.Equal(user.Username,
        jwt.Claims.First(c => c.Type == JwtRegisteredClaimNames.UniqueName).Value);

    var tokenId = jwt.Claims.First(
        c => c.Type == JwtRegisteredClaimNames.Jti).Value;

    Assert.False(string.IsNullOrWhiteSpace(tokenId));

    Assert.InRange(
        Math.Abs((expiresAt - jwt.ValidTo).TotalSeconds),
        0,
        1);

    // Verify signature, issuer, audience and expiration.
    var principal = handler.ValidateToken(
        accessToken,
        new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = options.Issuer,
            ValidateAudience = true,
            ValidAudience = options.Audience,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(options.SigningKey)),
            ClockSkew = TimeSpan.Zero
        },
        out _);

    Assert.Equal(
        user.Id.ToString(),
        principal.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? principal.FindFirstValue(JwtRegisteredClaimNames.Sub));
}
}
