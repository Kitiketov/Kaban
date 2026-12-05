using Contracts.Features.Boards.Get;
using Kaban.Worker.Features.Tasks;
using Kaban.Worker.Infrastructure.Database;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Kaban.Worker.Features.Boards;

public sealed class GetBoardConsumer(
    KabanDatabaseContext db,
    ILogger<GetBoardConsumer> logger)
    : IConsumer<GetBoardRequest>
{
    public async Task Consume(ConsumeContext<GetBoardRequest> context)
    {
        var request = context.Message;
        var ct = context.CancellationToken;

        var board = await db.Boards.AsNoTracking().Where(x => x.Id == request.BoardId)
            .Select(x => new { x.Id, x.ProjectId, x.Name }).FirstOrDefaultAsync(ct);

        if (board is null)
        {
            logger.LogWarning("Board {BoardId} was not found while loading it", request.BoardId);
            throw new InvalidOperationException("Board not found.");
        }

        var columns = await db.BoardColumns.AsNoTracking()
            .Where(x => x.BoardId == board.Id)
            .OrderBy(x => x.BoardOrder)
            .Include(x => x.Tasks)
            .ToListAsync(ct);

        var taskIds = columns.SelectMany(column => column.Tasks).Select(task => task.Id).ToArray();
        var assignees = await db.UserTasks.AsNoTracking()
            .Where(assignment => taskIds.Contains(assignment.TaskId))
            .GroupBy(assignment => assignment.TaskId)
            .Select(group => new { TaskId = group.Key, UserId = group.Min(assignment => assignment.UserId) })
            .ToDictionaryAsync(assignment => assignment.TaskId, assignment => (int?)assignment.UserId, ct);

        var details = columns.Select(column => new BoardColumnDetails(
                column.Id,
                column.ColumnName,
                column.BoardOrder,
                [.. column.Tasks.Select(task => task.ToTaskSuccess(assignees.GetValueOrDefault(task.Id)))]))
            .ToList();

        await context.RespondAsync(new GetBoardSuccess(board.Id, board.ProjectId, board.Name, details));

        logger.LogInformation("Loaded board {BoardId} with {ColumnCount} columns", board.Id, columns.Count);
    }
}
