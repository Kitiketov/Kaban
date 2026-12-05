using Contracts.Features.Tasks.Common;
using Kaban.Api.Common.Exceptions;
using MassTransit;

namespace Kaban.Api.Features.Tasks.Application.Common;

public static class TaskResponseExtensions
{
    public static void ThrowIfFailed(this Response<ITaskFailed> failed)
    {
        var detail = failed.Message.Detail;
        if (string.IsNullOrWhiteSpace(detail))
            throw new InvalidOperationException("Worker вернул отказ без описания.");

        throw new NotFoundException(detail);
    }

    public static TaskSuccess EnsureSuccess(this Response<TaskSuccess, ITaskFailed> response)
    {
        if (response.Is(out Response<TaskSuccess>? success))
            return success.Message;

        if (response.Is(out Response<ITaskFailed>? failed)) failed.ThrowIfFailed();

        throw new InvalidOperationException("Неизвестный ответ от обработчика очереди.");
    }
}
