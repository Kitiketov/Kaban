using Contracts.Features.Tasks.Update;
using Kaban.Worker.Features.Tasks.Application;
using MassTransit;

namespace Kaban.Worker.Features.Tasks.Presentation;

public class TasksUpdateConsumer(
    ITaskService taskService,
    ILogger<TasksUpdateConsumer> logger) : IConsumer<UpdateTaskRequest>
{
    public async Task Consume(ConsumeContext<UpdateTaskRequest> context)
    {
        var ct = context.CancellationToken;
        var message = context.Message;

        var updateTaskResult = await taskService.Update(message, ct);
        await updateTaskResult.Match(
            async success =>
            {
                logger.LogInformation("Updated task {TaskId}", success.Id);
                await context.RespondAsync(success);
            },
            async taskNotFound =>
            {
                logger.LogInformation("Cannot update task {TaskId}: task was not found", taskNotFound.TaskId);
                await context.RespondAsync(taskNotFound);
            },
            async columnNotFound =>
            {
                logger.LogInformation("Cannot update task: column {ColumnId} was not found on board {BoardId}",
                    columnNotFound.ColumnId, columnNotFound.BoardId);
                await context.RespondAsync(columnNotFound);
            },
            async userNotFound =>
            {
                logger.LogInformation("Cannot update task: user {UserId} was not found", userNotFound.UserId);
                await context.RespondAsync(userNotFound);
            }
        );
    }
}