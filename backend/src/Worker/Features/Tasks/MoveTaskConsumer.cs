using Contracts.Features.Boards;
using Contracts.Features.Tasks.Common;
using Contracts.Features.Tasks.Move;
using Kaban.Worker.Features.Boards;
using Kaban.Worker.Infrastructure.Database;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Kaban.Worker.Features.Tasks;

public sealed class MoveTaskConsumer(
    KabanDatabaseContext dbContext,
    BoardAccess boardAccess,
    TaskRankService rankService,
    TaskOperationTracker operationTracker,
    ILogger<MoveTaskConsumer> logger) : IConsumer<MoveTaskRequest>
{
    public async Task Consume(ConsumeContext<MoveTaskRequest> context)
    {
        var claim = await operationTracker.AcquireAsync<TaskSuccess>(context.Message.RequestId, context.CancellationToken);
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
        ConsumeContext<MoveTaskRequest> context,
        TaskOperationClaim<TaskSuccess> claim)
    {
        var ct = context.CancellationToken;
        var request = context.Message;

        logger.LogInformation("Moving task '{TaskId}' to column {ColumnId}", request.TaskId, request.ColumnId);

        var task = await dbContext.Tasks.FindAsync([request.TaskId], ct);
        if (task is null)
        {
            var failure = new TaskNotFound(request.TaskId);
            await operationTracker.RejectAsync(claim, null, failure, ct);
            await context.RespondAsync(failure);
            return;
        }

        var boardId = await boardAccess.GetCommonBoardIdAsync(task.BoardColumnId, request.ColumnId, ct);
        if (boardId is null)
        {
            var failure = new TaskColumnNotFound(0, request.ColumnId);
            await operationTracker.RejectAsync(claim, task.Id, failure, ct);
            await context.RespondAsync(failure);
            return;
        }

        await using var tx = await dbContext.Database.BeginTransactionAsync(ct);

        await dbContext.Database.AcquireResourceLockAsync(
            LockResource.BoardColumn, request.ColumnId, ct);

        var rankResult = await rankService.CalculateMoveRankAsync(
            request.ColumnId, request.PrevTaskId, request.NextTaskId, ct);

        if (rankResult.TryPickT1(out var rankError, out var newRank))
        {
            await operationTracker.RejectAsync(claim, task.Id, rankError, ct);
            await tx.CommitAsync(ct);
            await context.RespondAsync(rankError, rankError.GetType());
            return;
        }

        if (task.BoardColumnId != request.ColumnId)
            task.MoveToColumn(request.ColumnId, newRank);
        else
            task.SetRank(newRank);

        var assignedUserId = await dbContext.UserTasks
            .Where(ut => ut.TaskId == task.Id)
            .OrderBy(ut => ut.UserId)
            .Select(ut => (int?)ut.UserId)
            .FirstOrDefaultAsync(ct);

        await dbContext.SaveChangesAsync(ct);

        logger.LogInformation("Moved task {TaskId} to rank {Rank} in column {ColumnId}",
            task.Id, task.TaskRank, task.BoardColumnId);

        var success = task.ToTaskSuccess(assignedUserId);
        await operationTracker.SucceedAsync(claim, task.Id, success, ct);
        await tx.CommitAsync(ct);
        await context.RespondAsync(success);
        await context.Publish(new BoardChanged(boardId.Value), ct);
    }
}
