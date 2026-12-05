using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Kaban.Api.Features.Auth.Infrastructure;
using Kaban.Realtime.Features.Boards;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Kaban.Tests.Integration.Realtime;

[Trait("Category", "Integration")]
[Trait("TestId", "INT-RT-001")]
public sealed class BoardNegotiationTests
{
    [Theory]
    [InlineData("access", HttpStatusCode.OK)]
    [InlineData("refresh", HttpStatusCode.Forbidden)]
    [InlineData("none", HttpStatusCode.Unauthorized)]
    [InlineData("expired", HttpStatusCode.Unauthorized)]
    public async Task NegotiationRequiresAnUnexpiredAccessToken(string type, HttpStatusCode expected)
    {
        using var factory = new RealtimeApiFactory();
        using var client = factory.CreateClient();
        var tokens = new TokenService(factory.Auth).Create(7);
        var token = type switch
        {
            "access" => tokens.AccessToken,
            "refresh" => tokens.RefreshToken,
            "expired" => CreateExpiredToken(factory.Auth),
            _ => null
        };
        if (token is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var result = await client.PostAsync("/hubs/boards/negotiate?negotiateVersion=1", null);

        Assert.Equal(expected, result.StatusCode);
    }

    private static string CreateExpiredToken(AuthOptions options)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.SigningKey));
        var token = new JwtSecurityToken(options.Issuer, options.Audience,
            [new Claim("token_type", "access"), new Claim("user_id", "7")],
            DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddMinutes(-10),
            new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private sealed class RealtimeApiFactory : WebApplicationFactory<BoardHub>
    {
        public AuthOptions Auth { get; } = new(
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)), "qa-kaban", "qa-client");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("Auth:SigningKey", Auth.SigningKey);
            builder.UseSetting("Auth:Issuer", Auth.Issuer);
            builder.UseSetting("Auth:Audience", Auth.Audience);
            // Negotiation exercises the registered HTTP/JWT pipeline before any hub method or broker is involved.
            builder.ConfigureServices(services => services.RemoveAll<IHostedService>());
        }
    }
}
