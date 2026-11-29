using Contracts.Features.Boards;
using MassTransit;
using Microsoft.AspNetCore.SignalR;

namespace Kaban.Realtime.Features.Boards;

public sealed class BoardChangedConsumer(IHubContext<BoardHub, IBoardClient> hub) : IConsumer<BoardChanged>
{
    public Task Consume(ConsumeContext<BoardChanged> context) =>
        hub.Clients.Group(BoardHub.Group(context.Message.BoardId)).BoardChanged(context.Message.BoardId);
}
