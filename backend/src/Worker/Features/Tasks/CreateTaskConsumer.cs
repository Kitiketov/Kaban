using Contracts.Features.Boards;
using Contracts.Features.Tasks.Common;
using Contracts.Features.Tasks.Create;
using Kaban.Worker.Features.Boards;
using Kaban.Worker.Features.Tasks.Domain;
using Kaban.Worker.Infrastructure.Database;
using MassTransit;

namespace Kaban.Worker.Features.Tasks;

public sealed class CreateTaskConsumer(
    KabanDatabaseContext dbContext,
    BoardAccess boardAccess,
    TaskRankService rankService,
    ILogger<CreateTaskConsumer> logger) : IConsumer<CreateTaskRequest>
{
    public async Task Consume(ConsumeContext<CreateTaskRequest> context)
    {
        var ct = context.CancellationToken;
        var request = context.Message;

        logger.LogInformation("Creating task '{Name}' in column {ColumnId} of board {BoardId}",
            request.Name, request.ColumnId, request.KanbanId);

        var columnExists = await boardAccess.ColumnExistsOnBoardAsync(request.KanbanId, request.ColumnId, ct);
        if (!columnExists)
        {
            logger.LogWarning(
                "Task creation rejected: column {ColumnId} does not belong to board {BoardId}",
                request.ColumnId,
                request.KanbanId);
            await context.RespondAsync(new TaskColumnNotFound(request.KanbanId, request.ColumnId));
            return;
        }

        if (request.UserId.HasValue)
        {
            var userExists = await boardAccess.HasUserAccessAsync(request.UserId.Value, request.KanbanId, ct);
            if (!userExists)
            {
                logger.LogWarning(
                    "Task creation rejected: user {UserId} has no access to board {BoardId}",
                    request.UserId.Value,
                    request.KanbanId);
                await context.RespondAsync(new TaskUserNotFound(request.UserId.Value));
                return;
            }
        }

        await using var tx = await dbContext.Database.BeginTransactionAsync(ct);

        await dbContext.Database.AcquireResourceLockAsync(
            LockResource.BoardColumn, request.ColumnId, ct);

        var rank = await rankService.GetNextColumnRankAsync(request.ColumnId, ct);

        var task = Domain.Tasks.Create(
            name: request.Name,
            columnId: request.ColumnId,
            rank: rank,
            description: request.Description,
            priority: (PriorityEnum)request.Priority,
            deadline: request.Deadline
        );

        await dbContext.Tasks.AddAsync(task, ct);

        if (request.UserId.HasValue)
        {
            var userTask = new UserTasks
            {
                UserId = request.UserId.Value,
                Task = task
            };
            await dbContext.UserTasks.AddAsync(userTask, ct);
        }

        await dbContext.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        logger.LogInformation("Created task {TaskId} in column {ColumnId}", task.Id, task.BoardColumnId);

        await context.RespondAsync(task.ToTaskSuccess(request.UserId));
        await context.Publish(new BoardChanged(request.KanbanId), ct);
    }
}
