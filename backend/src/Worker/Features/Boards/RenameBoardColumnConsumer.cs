using Contracts.Features.Boards;
using Contracts.Features.Boards.RenameColumn;
using Kaban.Worker.Infrastructure.Database;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Kaban.Worker.Features.Boards;

public sealed class RenameBoardColumnConsumer(KabanDatabaseContext db, ILogger<RenameBoardColumnConsumer> logger)
    : IConsumer<RenameBoardColumnRequest>
{
    public async Task Consume(ConsumeContext<RenameBoardColumnRequest> context)
    {
        var request = context.Message;
        var ct = context.CancellationToken;

        var column = await db.BoardColumns.FirstOrDefaultAsync(x => x.Id == request.ColumnId, ct);

        if (column is null)
        {
            logger.LogWarning("Board column {ColumnId} was not found while renaming it", request.ColumnId);
            throw new InvalidOperationException("Board column not found.");
        }

        column.ColumnName = request.Name;
        await db.SaveChangesAsync(ct);
        await context.RespondAsync(new RenameBoardColumnSuccess(column.Id, column.BoardId, column.ColumnName,
            column.BoardOrder));
        await context.Publish(new BoardChanged(column.BoardId), ct);

        logger.LogInformation("Renamed board column {ColumnId} on board {BoardId}", column.Id, column.BoardId);
    }
}
