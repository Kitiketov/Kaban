using Contracts.Features.Tasks.Common;
using Kaban.Api.Common.Exceptions;
using Kaban.Api.Features.Tasks.Application.Common;
using Kaban.Api.Features.Tasks.Application.Create;
using Kaban.Worker.Features.Tasks;
using Kaban.Worker.Features.Tasks.Domain;
using MassTransit;
using Moq;
using Xunit;
using CreateTaskRequest = Contracts.Features.Tasks.Create.CreateTaskRequest;
using TaskEntity = Kaban.Worker.Features.Tasks.Domain.Tasks;

namespace Kaban.Tests.Unit.Tasks;

[Trait("Category", "Unit")]
public sealed class TaskBehaviorTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [Trait("TestId", "UNIT-TASK-002")]
    public void EmptyDomainInputsDoNotMutateTheTask(string invalid)
    {
        var task = TaskEntity.Create("Initial", 1, "0|hzzzzz:");
        Assert.Throws<ArgumentException>(() => TaskEntity.Create(invalid, 1, task.TaskRank));
        Assert.Throws<ArgumentException>(() => task.UpdateDetails(invalid, null, PriorityEnum.High, null));
        Assert.Throws<ArgumentException>(() => task.MoveToColumn(2, invalid));
        Assert.Throws<ArgumentException>(() => task.SetRank(invalid));
        Assert.Equal(("Initial", 1, "0|hzzzzz:"), (task.Name, task.BoardColumnId, task.TaskRank));
    }

    [Fact]
    [Trait("TestId", "UNIT-TASK-002")]
    public void MappingPreservesDomainChangesAndAssignee()
    {
        var task = TaskEntity.Create("  Draft  ", 1, "0|hzzzzz:");
        Assert.Equal("Draft", task.Name);
        var deadline = new DateTime(2030, 2, 1, 12, 0, 0, DateTimeKind.Utc);
        task.UpdateDetails("  Reviewed  ", "Scope", PriorityEnum.High, deadline);
        task.MoveToColumn(2, "0|i00007:");
        task.SetRank("0|i0000f:");
        var result = task.ToTaskSuccess(9);
        Assert.Equal(("Reviewed", "Scope", 3, deadline, 2, "0|i0000f:", 9),
            (result.Name, result.Description, result.Priority, result.Deadline, result.ColumnId, result.Rank, result.UserId));
    }

    [Fact]
    [Trait("TestId", "UNIT-TASK-003")]
    public async Task CreateHandlerWaitsForResponseAndForwardsTheExactCancellationToken()
    {
        var client = new Mock<IRequestClient<CreateTaskRequest>>(MockBehavior.Strict);
        var reply = new TaskCompletionSource<Response<TaskSuccess, ITaskFailed>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var command = new CreateTaskCommand("Draft", "Scope", 3, null, 7, 9, 2, [1], 42);
        client.Setup(x => x.GetResponse<TaskSuccess, ITaskFailed>(
                It.Is<CreateTaskRequest>(r => r.Name == "Draft" && r.Description == "Scope" && r.Priority == 3 &&
                                              r.KanbanId == 7 && r.UserId == 9 && r.ColumnId == 2 &&
                                              r.TagIds!.SequenceEqual(new[] { 1 }) && r.RequestId == 42),
                cancel.Token, It.IsAny<RequestTimeout>()))
            .Returns(reply.Task);
        var pending = new CreateTaskHandler(client.Object).Handle(command, cancel.Token);
        Assert.False(pending.IsCompleted);

        var success = new TaskSuccess { Id = 42, Name = "Canonical", Rank = "0|hzzzzz:", ColumnId = 2, Priority = 3, UserId = 10 };
        reply.SetResult(new Response<TaskSuccess, ITaskFailed>(
            Task.FromResult(Mock.Of<Response<TaskSuccess>>(x => x.Message == success)),
            new TaskCompletionSource<Response<ITaskFailed>>().Task));
        var result = await pending.WaitAsync(timeout.Token);
        Assert.Equal((42, "Canonical", 7, 10, 2), (result.Id, result.Name, result.KanbanId, result.UserId, result.ColumnId));
        client.VerifyAll();
    }

    [Fact]
    [Trait("TestId", "UNIT-TASK-003")]
    public async Task HandlerPropagatesCancellationWithoutAResult()
    {
        var client = new Mock<IRequestClient<CreateTaskRequest>>(MockBehavior.Strict);
        using var cancellation = new CancellationTokenSource();
        var pendingReply = new TaskCompletionSource<Response<TaskSuccess, ITaskFailed>>();
        client.Setup(x => x.GetResponse<TaskSuccess, ITaskFailed>(
                It.IsAny<CreateTaskRequest>(), cancellation.Token, It.IsAny<RequestTimeout>()))
            .Returns(() => pendingReply.Task.WaitAsync(cancellation.Token));

        var result = new CreateTaskHandler(client.Object)
            .Handle(new CreateTaskCommand("Draft", null, 0, null, 1, null, 1, null, 43), cancellation.Token);
        await cancellation.CancelAsync();
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => result);
        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    [Theory]
    [InlineData("task", 41)]
    [InlineData("column", 42)]
    [InlineData("assignee", 43)]
    [InlineData("neighbour", 44)]
    [Trait("TestId", "UNIT-TASK-004")]
    public void TypedBusinessFailuresMapToNotFound(string target, int id)
    {
        ITaskFailed failure = target switch
        {
            "task" => new TaskNotFound(id),
            "column" => new TaskColumnNotFound(1, id),
            "assignee" => new TaskUserNotFound(id),
            "neighbour" => new TaskNotInColumn(id, 1),
            _ => throw new ArgumentOutOfRangeException(nameof(target))
        };
        var reply = new Response<TaskSuccess, ITaskFailed>(
            new TaskCompletionSource<Response<TaskSuccess>>().Task,
            Task.FromResult(Mock.Of<Response<ITaskFailed>>(x => x.Message == failure)));
        var error = Assert.Throws<NotFoundException>(() => reply.EnsureSuccess());
        Assert.Contains(id.ToString(), error.Message);
    }

    [Fact]
    [Trait("TestId", "UNIT-TASK-004")]
    public void UnknownFailureSignalsAContractError()
    {
        var response = Mock.Of<Response<ITaskFailed>>(x => x.Message == Mock.Of<ITaskFailed>());
        Assert.Throws<InvalidOperationException>(response.ThrowIfFailed);
    }
}
