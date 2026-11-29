namespace Kaban.Realtime.Features.Boards;

public interface IBoardClient
{
    Task BoardChanged(int boardId);
}
