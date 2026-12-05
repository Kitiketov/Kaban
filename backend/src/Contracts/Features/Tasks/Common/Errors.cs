namespace Contracts.Features.Tasks.Common;

public interface ITaskFailed
{
    string Detail { get; }
}

public sealed record TaskNotFound(
    int TaskId,
    string Message = "Задача с указанным идентификатором не найдена") : ITaskFailed
{
    public string Detail => $"{Message} TaskId: {TaskId}";
}

public sealed record TaskColumnNotFound(
    int BoardId,
    int ColumnId,
    string Message = "Указанная колонка не существует или не принадлежит данной доске") : ITaskFailed
{
    public string Detail => $"{Message} ColumnId: {ColumnId} BoardId: {BoardId}";
}

public sealed record TaskUserNotFound(
    int UserId,
    string Message = "Пользователь с указанным идентификатором не найден") : ITaskFailed
{
    public string Detail => $"{Message} UserId: {UserId}";
}

public sealed record TaskNotInColumn(
    int TaskId,
    int ColumnId,
    string Message = "Задача не существует в заданной колонке") : ITaskFailed
{
    public string Detail => $"{Message} TaskId: {TaskId} ColumnId: {ColumnId}";
}
