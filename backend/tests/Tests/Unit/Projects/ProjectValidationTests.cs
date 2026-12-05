using Kaban.Api.Features.Projects.Application.CreateProject;
using Xunit;

namespace Kaban.Tests.Unit.Projects;

[Trait("Category", "Unit")]
[Trait("TestId", "UNIT-PROJECT-001")]
public sealed class ProjectValidationTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(64, true)]
    [InlineData(65, false)]
    public void ProjectNameIsRequiredAndLimitedTo64Characters(int length, bool valid)
    {
        var input = new CreateProjectCommand(1, 2, new string('N', length));
        var result = new CreateProjectValidator().Validate(input);
        Assert.Equal(valid, result.IsValid);
        if (!valid)
            Assert.Equal("Name", Assert.Single(result.Errors).PropertyName);
    }
}
