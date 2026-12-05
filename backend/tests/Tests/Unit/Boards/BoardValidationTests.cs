using Kaban.Api.Features.Boards.Application.AddBoardColumn;
using Kaban.Api.Features.Boards.Application.CreateBoard;
using Kaban.Api.Features.Boards.Application.RenameBoard;
using Kaban.Api.Features.Boards.Application.RenameBoardColumn;
using Xunit;

namespace Kaban.Tests.Unit.Boards;

[Trait("Category", "Unit")]
[Trait("TestId", "UNIT-BOARD-001")]
public sealed class BoardValidationTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(64, true)]
    [InlineData(65, false)]
    public void BoardAndColumnNamesShareTheCreateAndRenameBoundary(int length, bool valid)
    {
        var name = new string('X', length);
        var create = new CreateBoardValidator().Validate(new CreateBoardCommand(1, name));
        var rename = new RenameBoardValidator().Validate(new RenameBoardCommand(1, name));
        var addColumn = new AddBoardColumnValidator().Validate(new AddBoardColumnCommand(1, name));
        var renameColumn = new RenameBoardColumnValidator().Validate(new RenameBoardColumnCommand(1, name));

        Assert.All(new[] { create, rename, addColumn, renameColumn }, result =>
        {
            Assert.Equal(valid, result.IsValid);
            if (!valid)
                Assert.Equal("Name", Assert.Single(result.Errors).PropertyName);
        });
    }
}
