using Contracts.Features.Boards;
using Contracts.Features.Boards.Rename;
using Kaban.Worker.Infrastructure.Database;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Kaban.Worker.Features.Boards;

public sealed class RenameBoardConsumer(KabanDatabaseContext db, ILogger<RenameBoardConsumer> logger)
    : IConsumer<RenameBoardRequest>
{
    public async Task Consume(ConsumeContext<RenameBoardRequest> context)
    {
        var request = context.Message;
        var ct = context.CancellationToken;

        var board = await db.Boards.FirstOrDefaultAsync(x => x.Id == request.BoardId, ct);

        if (board is null)
        {
            logger.LogWarning("Board {BoardId} was not found while renaming it", request.BoardId);
            throw new InvalidOperationException("Board not found.");
        }

        board.Name = request.Name;
        await db.SaveChangesAsync(ct);
        await context.RespondAsync(new RenameBoardSuccess(board.Id, board.ProjectId, board.Name));
        await context.Publish(new BoardChanged(board.Id), ct);
        logger.LogInformation("Renamed board {BoardId} in project {ProjectId}", board.Id, board.ProjectId);
    }
}
