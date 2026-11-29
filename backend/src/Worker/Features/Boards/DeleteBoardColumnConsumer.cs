using Contracts.Features.Boards;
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

        var deleted = false;
        int? boardId = null;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await db.Database.AcquireResourceLockAsync(LockResource.BoardColumn, request.ColumnId, ct);

            var column = await db.BoardColumns.FirstOrDefaultAsync(x => x.Id == request.ColumnId, ct);
            
            if (column is not null)
            {
                boardId = column.BoardId;
                db.Remove(column);
                await db.SaveChangesAsync(ct);
                deleted = true;
            }

            await tx.CommitAsync(ct);
        }

        await context.RespondAsync(new DeleteBoardColumnSuccess(deleted));

        if (deleted)
        {
            logger.LogInformation("Deleted board column {ColumnId}", request.ColumnId);
            await context.Publish(new BoardChanged(boardId!.Value), ct);
        }
        else
        {
            logger.LogInformation(
                "Board column {ColumnId} was not found; nothing to delete",
                request.ColumnId);
        }
    }
}
