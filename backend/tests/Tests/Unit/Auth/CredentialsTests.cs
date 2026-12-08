using System.IdentityModel.Tokens.Jwt;
using Kaban.Api.Features.Auth.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Xunit;

namespace Kaban.Tests.Unit.Auth;

[Trait("Category", "Unit")]
[Trait("TestId", "UNIT-AUTH-001")]
public sealed class CredentialsTests
{
    [Fact]
    public void PasswordHashesAreSaltedAndWrongCredentialsAreRejected()
    {
        const string password = "the password for this test only";
        var service = new CredentialsService(new PasswordHasher<object>());

        var first = service.Hash(password);
        var second = service.Hash(password);

        Assert.NotEqual(first, second);
        Assert.NotEqual(password, first);
        Assert.True(service.Verify(password, first));
        Assert.True(service.Verify(password, second));
        Assert.False(service.Verify("another password", first));
        Assert.False(service.Verify(password, null));
    }

    [Fact]
    public void TokenPairUsesDistinctClaimsAndConfiguredLifetimes()
    {
        var options = new AuthOptions(new string('t', 48), "qa-issuer", "qa-client", 8, 2);
        var pair = new TokenService(options).Create(71);
        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
        var parameters = TokenService.ValidationParameters(options);

        var access = handler.ValidateToken(pair.AccessToken, parameters, out var signedAccess);
        var refresh = handler.ValidateToken(pair.RefreshToken, parameters, out var signedRefresh);

        Assert.Equal("71", access.FindFirst("user_id")?.Value);
        Assert.Equal("71", refresh.FindFirst("user_id")?.Value);
        Assert.Equal("access", access.FindFirst("token_type")?.Value);
        Assert.Equal("refresh", refresh.FindFirst("token_type")?.Value);
        Assert.NotEqual(access.FindFirst("jti")?.Value, refresh.FindFirst("jti")?.Value);
        Assert.Equal(TimeSpan.FromMinutes(8), signedAccess.ValidTo - signedAccess.ValidFrom);
        Assert.Equal(TimeSpan.FromDays(2), signedRefresh.ValidTo - signedRefresh.ValidFrom);
    }
}
