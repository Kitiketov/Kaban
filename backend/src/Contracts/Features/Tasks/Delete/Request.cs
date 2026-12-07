namespace Contracts.Features.Tasks.Delete;

public sealed record DeleteTaskRequest(
    int TaskId, 
    int RequestId);
