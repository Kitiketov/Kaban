using Contracts.Features.Boards;
using Contracts.Features.Tasks.Common;
using Contracts.Features.Tasks.Delete;
using Kaban.Worker.Infrastructure.Database;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Kaban.Worker.Features.Tasks;

public sealed class DeleteTaskConsumer(
    KabanDatabaseContext dbContext,
    ILogger<DeleteTaskConsumer> logger) : IConsumer<DeleteTaskRequest>
{
    public async Task Consume(ConsumeContext<DeleteTaskRequest> context)
    {
        var ct = context.CancellationToken;
        var request = context.Message;

        logger.LogInformation("Deleting task '{TaskId}'", request.TaskId);
        var boardId = await dbContext.Tasks
            .Where(t => t.Id == request.TaskId)
            .Select(t => (int?)t.BoardColumn!.BoardId)
            .FirstOrDefaultAsync(ct);
        if (boardId is null)
        {
            await context.RespondAsync(new TaskNotFound(request.TaskId));
            return;
        }
        
        var affected = await dbContext.Tasks.Where(t => t.Id == request.TaskId).ExecuteDeleteAsync(ct);
        if (affected == 0)
        {
            await context.RespondAsync(new TaskNotFound(request.TaskId));
            return;
        }

        await dbContext.SaveChangesAsync(ct);

        logger.LogInformation("Deleted task '{TaskId}'", request.TaskId);
        await context.RespondAsync(new DeleteTaskSuccess(request.TaskId));
        await context.Publish(new BoardChanged(boardId.Value), ct);
    }
}
