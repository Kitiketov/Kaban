using Contracts.Features.Tasks.Common;
using Contracts.Features.Tasks.Update;
using Kaban.Api.Features.Tasks.Application.Common;
using Kaban.Api.Features.Tasks.Application.DTO;
using MassTransit;
using MediatR;

namespace Kaban.Api.Features.Tasks.Application.Update;

public class Handler(IRequestClient<UpdateTaskRequest> requestClient)
    : IRequestHandler<UpdateTaskCommand, TaskDto>
{
    public async Task<TaskDto> Handle(UpdateTaskCommand command, CancellationToken ct)
    {
        var updateTaskRequest = new UpdateTaskRequest(
            command.TaskId,
            command.Name,
            command.Description,
            command.Priority,
            command.Deadline,
            command.UserId,
            command.ColumnId,
            command.TagIds,
            command.RequestId
        );
        var response = await requestClient.GetResponse<
            TaskSuccess,
            ITaskFailed>(updateTaskRequest, ct);

        var taskData = response.EnsureSuccess();
        return TaskDto.FromSuccess(taskData);
    }
}
