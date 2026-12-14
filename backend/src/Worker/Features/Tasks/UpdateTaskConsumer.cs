using Contracts.Features.Boards;
using Contracts.Features.Tasks.Common;
using Contracts.Features.Tasks.Update;
using Kaban.Worker.Features.Boards;
using Kaban.Worker.Features.Tasks.Domain;
using Kaban.Worker.Infrastructure.Database;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Kaban.Worker.Features.Tasks;

public sealed class UpdateTaskConsumer(
    KabanDatabaseContext dbContext,
    BoardAccess boardAccess,
    TaskRankService rankService,
    TaskOperationTracker operationTracker,
    ILogger<UpdateTaskConsumer> logger) : IConsumer<UpdateTaskRequest>
{
    public async Task Consume(ConsumeContext<UpdateTaskRequest> context)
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
        ConsumeContext<UpdateTaskRequest> context,
        TaskOperationClaim<TaskSuccess> claim)
    {
        var ct = context.CancellationToken;
        var request = context.Message;

        logger.LogInformation("Updating task '{TaskId}'", request.TaskId);

        var task = await dbContext.Tasks.FindAsync([request.TaskId], ct);
        if (task is null)
        {
            var failure = new TaskNotFound(request.TaskId);
            await operationTracker.RejectAsync(claim, null, failure, ct);
            await context.RespondAsync(failure);
            return;
        }

        var isColumnChanged = task.BoardColumnId != request.ColumnId;
        var boardId = await boardAccess.GetCommonBoardIdAsync(task.BoardColumnId, request.ColumnId, ct);

        if (boardId is null)
        {
            var failure = new TaskColumnNotFound(0, request.ColumnId);
            await operationTracker.RejectAsync(claim, task.Id, failure, ct);
            await context.RespondAsync(failure);
            return;
        }

        if (request.UserId.HasValue)
        {
            var userHasAccess = await boardAccess.HasUserAccessAsync(request.UserId.Value, boardId!.Value, ct);
            if (!userHasAccess)
            {
                var failure = new TaskUserNotFound(request.UserId.Value);
                await operationTracker.RejectAsync(claim, task.Id, failure, ct);
                await context.RespondAsync(failure);
                return;
            }
        }

        await using var tx = await dbContext.Database.BeginTransactionAsync(ct);

        if (isColumnChanged)
        {
            await dbContext.Database.AcquireResourceLockAsync(
                LockResource.BoardColumn, request.ColumnId, ct);

            var newRank = await rankService.GetNextColumnRankAsync(request.ColumnId, ct);
            task.MoveToColumn(request.ColumnId, newRank);
        }

        var existingUserTasks = await dbContext.UserTasks
            .Where(ut => ut.TaskId == task.Id)
            .ToListAsync(ct);

        if (request.UserId.HasValue)
        {
            var targetUserId = request.UserId.Value;
            var isAlreadyAssigned = existingUserTasks.Count == 1 && existingUserTasks[0].UserId == targetUserId;

            if (!isAlreadyAssigned)
            {
                dbContext.UserTasks.RemoveRange(existingUserTasks);
                await dbContext.UserTasks.AddAsync(new UserTasks
                {
                    UserId = targetUserId,
                    TaskId = task.Id
                }, ct);
            }
        }
        else if (existingUserTasks.Count > 0)
        {
            dbContext.UserTasks.RemoveRange(existingUserTasks);
        }

        task.UpdateDetails(
            name: request.Name,
            description: request.Description,
            priority: (PriorityEnum)request.Priority,
            deadline: request.Deadline
        );

        await dbContext.SaveChangesAsync(ct);
        var success = task.ToTaskSuccess(request.UserId);
        await operationTracker.SucceedAsync(claim, task.Id, success, ct);
        await tx.CommitAsync(ct);

        logger.LogInformation("Updated task '{TaskId}'", task.Id);

        await context.RespondAsync(success);
        await context.Publish(new BoardChanged(boardId.Value), ct);
    }
}
