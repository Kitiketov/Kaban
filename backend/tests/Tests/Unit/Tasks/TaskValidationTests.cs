using Kaban.Api.Features.Tasks.Application.Create;
using Kaban.Api.Features.Tasks.Application.Delete;
using Kaban.Api.Features.Tasks.Application.Move;
using Kaban.Api.Features.Tasks.Application.Update;
using Xunit;

namespace Kaban.Tests.Unit.Tasks;

[Trait("Category", "Unit")]
[Trait("TestId", "UNIT-TASK-001")]
public sealed class TaskValidationTests
{
    private static readonly CreateTaskCommand Valid = new("A", null, 2, null, 1, null, 1, null, 1);
    private readonly CreateTaskCommandValidator _validator = new();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void MissingNameIsRejected(string? name)
    {
        var result = _validator.Validate(Valid with { Name = name! });
        Assert.Equal("Name", Assert.Single(result.Errors).PropertyName);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(64, true)]
    [InlineData(65, false)]
    public void NameLengthBoundary(int length, bool valid)
    {
        var result = _validator.Validate(Valid with { Name = new string('x', length) });
        Assert.Equal(valid, result.IsValid);
        if (!valid)
            Assert.Equal("Name", Assert.Single(result.Errors).PropertyName);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(4, true)]
    [InlineData(5, false)]
    public void PriorityBoundary(int priority, bool valid)
    {
        var result = _validator.Validate(Valid with { Priority = priority });
        Assert.Equal(valid, result.IsValid);
        if (!valid)
            Assert.Equal("Priority", Assert.Single(result.Errors).PropertyName);
    }

    [Theory]
    [InlineData(0, 1, "KanbanId")]
    [InlineData(-1, 1, "KanbanId")]
    [InlineData(1, 0, "ColumnId")]
    [InlineData(1, -1, "ColumnId")]
    public void BoardAndColumnIdentifiersArePositive(int boardId, int columnId, string property)
    {
        var result = _validator.Validate(Valid with { KanbanId = boardId, ColumnId = columnId });
        Assert.Equal(property, Assert.Single(result.Errors).PropertyName);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    public void AssigneeMayBeOmittedButMustBePositiveWhenPresent(int? userId, bool valid)
    {
        var result = _validator.Validate(Valid with { UserId = userId });
        Assert.Equal(valid, result.IsValid);
        if (!valid)
            Assert.Equal("UserId", Assert.Single(result.Errors).PropertyName);
    }

    [Fact]
    public void TagIdentifiersMayBeOmittedOrEmpty()
    {
        Assert.True(_validator.Validate(Valid).IsValid);
        Assert.True(_validator.Validate(Valid with { TagIds = [] }).IsValid);
        Assert.True(_validator.Validate(Valid with { TagIds = [1, 2] }).IsValid);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ValidationIdentifiesTheInvalidTagElement(int id)
    {
        var result = _validator.Validate(Valid with { TagIds = [1, id] });
        Assert.Equal("TagIds[1]", Assert.Single(result.Errors).PropertyName);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void TaskMutationsRequirePositiveTargetIdentifier(int id)
    {
        var update = new UpdateTaskCommandValidator().Validate(new UpdateTaskCommand(id, "A", null, 2, null, null, 1, null, 1));
        var move = new MoveTaskCommandValidator().Validate(new MoveTaskCommand(id, 1, null, null, 1));
        var delete = new DeleteTaskCommandValidator().Validate(new DeleteTaskCommand(id, 1));
        Assert.Equal("TaskId", Assert.Single(update.Errors).PropertyName);
        Assert.Equal("TaskId", Assert.Single(move.Errors).PropertyName);
        Assert.Equal("TaskId", Assert.Single(delete.Errors).PropertyName);
    }
}
