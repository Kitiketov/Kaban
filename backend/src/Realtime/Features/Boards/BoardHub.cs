using System.Globalization;
using Contracts.Features.Boards.CheckAccess;
using MassTransit;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
namespace Kaban.Realtime.Features.Boards;

[Authorize]
public sealed class BoardHub(IRequestClient<CheckBoardAccessRequest> access) : Hub<IBoardClient>
{
    internal const string Route = "/hubs/boards";

    public async Task JoinBoard(int boardId)
    {
        var actor = Context.User?.FindFirst("user_id")?.Value;
        if (boardId <= 0 || !int.TryParse(actor, NumberStyles.None, CultureInfo.InvariantCulture, out var actorId)
                         || actorId <= 0)
            throw new HubException("Board access denied.");
        var ct = Context.ConnectionAborted;
        var result =
            await access.GetResponse<CheckBoardAccessResult>(new CheckBoardAccessRequest(boardId, actorId), ct);
        if (!result.Message.Allowed)
            throw new HubException("Board access denied.");
        await Groups.AddToGroupAsync(Context.ConnectionId, Group(boardId), ct);
    }

    internal static string Group(int boardId) => $"board:{boardId}";
}
