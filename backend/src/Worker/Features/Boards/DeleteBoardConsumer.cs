using Contracts.Features.Boards.Delete;
using Kaban.Worker.Infrastructure.Database;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Kaban.Worker.Features.Boards;

public sealed class DeleteBoardConsumer(KabanDatabaseContext db, ILogger<DeleteBoardConsumer> logger)
    : IConsumer<DeleteBoardRequest>
{
    public async Task Consume(ConsumeContext<DeleteBoardRequest> context)
    {
        var request = context.Message;
        var ct = context.CancellationToken;

        var board = await db.Boards.FirstOrDefaultAsync(x => x.Id == request.BoardId, ct);
        if (board is null)
        {
            await context.RespondAsync(new DeleteBoardSuccess(false));
            logger.LogInformation("Board {BoardId} was not found; nothing to delete", request.BoardId);
            return;
        }

        db.Remove(board);
        await db.SaveChangesAsync(ct);
        await context.RespondAsync(new DeleteBoardSuccess(true));

        logger.LogInformation("Deleted board {BoardId}", request.BoardId);
    }
}