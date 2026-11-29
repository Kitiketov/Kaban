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

        var boardId = default(int?);
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await db.Database.AcquireResourceLockAsync(LockResource.BoardColumn, request.ColumnId, ct);

            var column = await db.BoardColumns.FirstOrDefaultAsync(x => x.Id == request.ColumnId, ct);
            if (column is not null)
            {
                db.Remove(column);
                await db.SaveChangesAsync(ct);
                boardId = column.BoardId;
            }

            await tx.CommitAsync(ct);
        }

        await context.RespondAsync(new DeleteBoardColumnSuccess(boardId.HasValue));
        if (boardId is { } changedBoardId)
        {
            await context.Publish(new BoardChanged(changedBoardId), ct);
            logger.LogInformation("Deleted board column {ColumnId}", request.ColumnId);
        }
        else
        {
            logger.LogInformation(
                "Board column {ColumnId} was not found; nothing to delete",
                request.ColumnId);
        }
    }
}
