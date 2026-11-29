namespace Contracts.Features.Boards.CheckAccess;

public sealed record CheckBoardAccessRequest(int BoardId, int ActorId);
