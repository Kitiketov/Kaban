using Kaban.Api.Features.Teams.Application.ChangeMemberRole;
using Kaban.Api.Features.Teams.Application.CreateTeamRole;
using Xunit;

namespace Kaban.Tests.Unit.Teams;

[Trait("Category", "Unit")]
[Trait("TestId", "UNIT-TEAM-001")]
public sealed class TeamValidationTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(64, true)]
    [InlineData(65, false)]
    public void RoleNameHasTheSameBoundaryForCreationAndAssignment(int length, bool valid)
    {
        var role = new string('a', length);
        var create = new CreateTeamRoleValidator().Validate(new CreateTeamRoleCommand(1, 2, role));
        var change = new ChangeMemberRoleValidator().Validate(new ChangeMemberRoleCommand(1, 2, 3, role));
        Assert.All(new[] { create, change }, result =>
        {
            Assert.Equal(valid, result.IsValid);
            if (!valid)
                Assert.Equal("Role", Assert.Single(result.Errors).PropertyName);
        });
    }
}
