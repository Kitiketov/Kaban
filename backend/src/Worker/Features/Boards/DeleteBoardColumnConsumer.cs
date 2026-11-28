using Contracts.Features.Boards.DeleteColumn;
using Kaban.Worker.Infrastructure.Database;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Kaban.Worker.Features.Boards;

public sealed class DeleteBoardColumnConsumer(KabanDatabaseContext db, ILogger<DeleteBoardColumnConsumer> logger)
    : IConsumer<DeleteBoardColumnRequest>
{
    public async Task Consume(ConsumeContext<DeleteBoardColumnRequest> context)
    {
        var request = context.Message;
        var ct = context.CancellationToken;

        var column = await db.BoardColumns.FirstOrDefaultAsync(x => x.Id == request.ColumnId, ct);
        if (column is null)
        {
            await context.RespondAsync(new DeleteBoardColumnSuccess(false));
            logger.LogInformation("Board column {ColumnId} was not found; nothing to delete", request.ColumnId);
            return;
        }

        db.Remove(column);
        await db.SaveChangesAsync(ct);
        await context.RespondAsync(new DeleteBoardColumnSuccess(true));

        logger.LogInformation("Deleted board column {ColumnId}", request.ColumnId);
    }
}