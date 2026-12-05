using Kaban.Api.Features.Users.Application.Register;
using Kaban.Api.Features.Users.Application.Search;
using Xunit;

namespace Kaban.Tests.Unit.Users;

[Trait("Category", "Unit")]
[Trait("TestId", "UNIT-USER-001")]
public sealed class UserValidationTests
{
    [Theory]
    [InlineData(7, false)]
    [InlineData(8, true)]
    [InlineData(1024, true)]
    [InlineData(1025, false)]
    public void RegistrationEnforcesPasswordLength(int length, bool valid)
    {
        var command = new RegisterUserCommand("qa@example.test", "Test User", new string('X', length));
        var result = new RegisterUserValidator().Validate(command);
        Assert.Equal(valid, result.IsValid);
        if (!valid)
            Assert.Equal("Password", Assert.Single(result.Errors).PropertyName);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(100, true)]
    [InlineData(101, false)]
    public void SearchBoundsTheNumberOfResults(int limit, bool valid)
    {
        var result = new SearchUsersValidator().Validate(new SearchUsersQuery(1, "qa", limit));
        Assert.Equal(valid, result.IsValid);
        if (!valid)
            Assert.Equal("Limit", Assert.Single(result.Errors).PropertyName);
    }
}
