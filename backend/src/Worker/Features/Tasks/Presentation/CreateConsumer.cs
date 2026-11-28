using System.Diagnostics;
using Contracts.Features.Tasks.Common;
using Contracts.Features.Tasks.Create;
using Kaban.Worker.Features.Tasks.Application;
using MassTransit;

namespace Kaban.Worker.Features.Tasks.Presentation;

public class TaskCreateConsumer(
    ITaskService taskService,
    ILogger<TaskCreateConsumer> logger) : IConsumer<CreateTaskRequest>
{
    public async Task Consume(ConsumeContext<CreateTaskRequest> context)
    {
        var ct = context.CancellationToken;
        var message = context.Message;

        var result = await taskService.Create(message, ct);
        await result.Match(
            async success =>
            {
                logger.LogInformation("Created task {TaskId} in column {ColumnId}", success.Id, success.ColumnId);
                await context.RespondAsync(success);
            },
            async columnNotFound =>
            {
                logger.LogWarning("Cannot create task: column {ColumnId} was not found on board {BoardId}",
                    columnNotFound.ColumnId, columnNotFound.BoardId);
                await context.RespondAsync(columnNotFound);
            },
            async userNotFound =>
            {
                logger.LogWarning("Cannot create task: user {UserId} was not found", userNotFound.UserId);
                await context.RespondAsync(userNotFound);
            }
        );
    }
}