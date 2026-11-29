using Contracts.Features.Boards.CheckAccess;
using MassTransit;

namespace Kaban.Worker.Features.Boards;

public sealed class BoardCheckAccessConsumer(BoardAccess boardAccess) : IConsumer<CheckBoardAccessRequest>
{
    public async Task Consume(ConsumeContext<CheckBoardAccessRequest> context)
    {
        var request = context.Message;
        var allowed = await boardAccess.HasUserAccessAsync(request.ActorId, request.BoardId, context.CancellationToken);
        await context.RespondAsync(new CheckBoardAccessResult(allowed));
    }
}
