using Contracts.Features.Tasks.Move;
using Kaban.Worker.Features.Tasks.Application;
using MassTransit;

namespace Kaban.Worker.Features.Tasks.Presentation;

public class TasksMoveConsumer(
    ITaskService taskService,
    ILogger<TasksMoveConsumer> logger) : IConsumer<MoveTaskRequest>
{
    public async Task Consume(ConsumeContext<MoveTaskRequest> context)
    {
        var ct = context.CancellationToken;
        var message = context.Message;

        var moveTaskResult = await taskService.Move(message, ct);
        await moveTaskResult.Match(
            async success =>
            {
                logger.LogInformation("Moved task {TaskId} to column {ColumnId}", success.Id, success.ColumnId);
                await context.RespondAsync(success);
            },
            async taskNotFound =>
            {
                logger.LogInformation("Cannot move task {TaskId}: task was not found", taskNotFound.TaskId);
                await context.RespondAsync(taskNotFound);
            },
            async columnNotFound =>
            {
                logger.LogInformation("Cannot move task: column {ColumnId} was not found on board {BoardId}",
                    columnNotFound.ColumnId, columnNotFound.BoardId);
                await context.RespondAsync(columnNotFound);
            },
            async taskNotInColumn =>
            {
                logger.LogInformation("Cannot move task: task {TaskId} is not in column {ColumnId}",
                    taskNotInColumn.TaskId, taskNotInColumn.ColumnId);
                await context.RespondAsync(taskNotInColumn);
            }
        );
    }
}