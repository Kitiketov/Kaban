using Contracts.Features.Boards;
using Contracts.Features.Tasks.Common;
using Contracts.Features.Tasks.Delete;
using Kaban.Worker.Infrastructure.Database;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Kaban.Worker.Features.Tasks;

public sealed class DeleteTaskConsumer(
    KabanDatabaseContext dbContext,
    TaskOperationTracker operationTracker,
    ILogger<DeleteTaskConsumer> logger) : IConsumer<DeleteTaskRequest>
{
    public async Task Consume(ConsumeContext<DeleteTaskRequest> context)
    {
        var claim = await operationTracker.AcquireAsync<DeleteTaskSuccess>(
            context.Message.RequestId, context.CancellationToken);
        if (await context.RespondIfReplayedAsync(claim))
            return;

        try
        {
            await ProcessAsync(context, claim);
        }
        catch (Exception exception)
        {
            await operationTracker.MarkFailureAsync(
                claim,
                TaskOperationTracker.ShouldDeadLetter(exception, context.GetRetryAttempt()),
                context.CancellationToken);
            throw;
        }
    }

    private async Task ProcessAsync(
        ConsumeContext<DeleteTaskRequest> context,
        TaskOperationClaim<DeleteTaskSuccess> claim)
    {
        var ct = context.CancellationToken;
        var request = context.Message;

        logger.LogInformation("Deleting task '{TaskId}'", request.TaskId);

        await using var tx = await dbContext.Database.BeginTransactionAsync(ct);
        var boardId = await dbContext.Tasks
            .Where(t => t.Id == request.TaskId)
            .Select(t => (int?)t.BoardColumn!.BoardId)
            .FirstOrDefaultAsync(ct);

        if (boardId is null)
        {
            var failure = new TaskNotFound(request.TaskId);
            await operationTracker.RejectAsync(claim, null, failure, ct);
            await tx.CommitAsync(ct);
            await context.RespondAsync(failure);
            return;
        }

        var affected = await dbContext.Tasks
            .Where(t => t.Id == request.TaskId)
            .ExecuteDeleteAsync(ct);
        if (affected == 0)
        {
            var failure = new TaskNotFound(request.TaskId);
            await operationTracker.RejectAsync(claim, null, failure, ct);
            await tx.CommitAsync(ct);
            await context.RespondAsync(failure);
            return;
        }

        var success = new DeleteTaskSuccess(request.TaskId);
        await operationTracker.SucceedAsync(claim, null, success, ct);
        await tx.CommitAsync(ct);

        logger.LogInformation("Deleted task '{TaskId}'", request.TaskId);
        await context.RespondAsync(success);
        await context.Publish(new BoardChanged(boardId.Value), ct);
    }
}
