using Contracts.Features.Tasks.Delete;
using Kaban.Worker.Features.Tasks.Application;
using MassTransit;

namespace Kaban.Worker.Features.Tasks.Presentation;

public class TaskDeleteConsumer(
    ITaskService taskService,
    ILogger<TaskDeleteConsumer> logger) : IConsumer<DeleteTaskRequest>
{
    public async Task Consume(ConsumeContext<DeleteTaskRequest> context)
    {
        var ct = context.CancellationToken;
        var message = context.Message;

        var deleteTaskResult = await taskService.Delete(message, ct);
        await deleteTaskResult.Match(
            async success =>
            {
                logger.LogInformation("Deleted task {TaskId}", success.TaskId);
                await context.RespondAsync(success);
            },
            async taskNotFound =>
            {
                logger.LogInformation("Cannot delete task {TaskId}: task was not found", taskNotFound.TaskId);
                await context.RespondAsync(taskNotFound);
            }
        );
    }
}