using System.Text.Json;
using Contracts.Features.Tasks.Common;
using Kaban.Worker.Features.Tasks.Domain;
using Kaban.Worker.Infrastructure.Database;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Kaban.Worker.Features.Tasks;

public sealed class TaskOperationTracker(
    KabanDatabaseContext db,
    ILogger<TaskOperationTracker> logger)
{
    public const int MaxRetryAttempts = 2;
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(2);

    public static bool ShouldDeadLetter(Exception exception, int retryAttempt) =>
        retryAttempt >= MaxRetryAttempts || exception is ArgumentException or JsonException;

    public async Task<TaskOperationClaim<TSuccess>> AcquireAsync<TSuccess>(
        int requestId,
        CancellationToken ct)
        where TSuccess : class
    {
        if (requestId <= 0)
            throw new ArgumentOutOfRangeException(nameof(requestId));

        while (true)
        {
            var operation = await db.WorkerOperations.AsNoTracking()
                .SingleOrDefaultAsync(x => x.RequestId == requestId, ct);

            if (operation is null)
            {
                var token = Guid.NewGuid();
                var created = new WorkerOperation
                {
                    RequestId = requestId,
                    Status = WorkerOperationStatus.Processing,
                    Attempts = 1,
                    LastUpdated = DateTime.UtcNow,
                    LeaseToken = token,
                    LeaseUntil = DateTime.UtcNow.Add(LeaseDuration)
                };

                db.WorkerOperations.Add(created);
                try
                {
                    await db.SaveChangesAsync(ct);
                    return TaskOperationClaim<TSuccess>.Acquired(created.OperationId, token);
                }
                catch (DbUpdateException exception) when (IsUniqueViolation(exception))
                {
                    db.Entry(created).State = EntityState.Detached;
                    continue;
                }
            }

            if (operation.Status is WorkerOperationStatus.Succeeded or WorkerOperationStatus.Rejected)
                return ReadCompleted<TSuccess>(operation);

            if (operation.Status == WorkerOperationStatus.DeadLettered)
                throw new InvalidOperationException("Операция уже помещена в очередь ошибок.");

            var now = DateTime.UtcNow;
            if (operation.LeaseUntil > now)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
                continue;
            }

            var newToken = Guid.NewGuid();
            var newLeaseUntil = now.Add(LeaseDuration);
            var claimed = await db.WorkerOperations
                .Where(x => x.OperationId == operation.OperationId
                            && x.Status != WorkerOperationStatus.Succeeded
                            && x.Status != WorkerOperationStatus.Rejected
                            && x.Status != WorkerOperationStatus.DeadLettered
                            && (x.LeaseUntil == null || x.LeaseUntil <= now))
                .ExecuteUpdateAsync(update => update
                    .SetProperty(x => x.Status, WorkerOperationStatus.Processing)
                    .SetProperty(x => x.Attempts, x => x.Attempts + 1)
                    .SetProperty(x => x.LastUpdated, now)
                    .SetProperty(x => x.LeaseToken, newToken)
                    .SetProperty(x => x.LeaseUntil, newLeaseUntil), ct);

            if (claimed == 1)
                return TaskOperationClaim<TSuccess>.Acquired(operation.OperationId, newToken);
        }
    }

    public Task SucceedAsync<TSuccess>(
        TaskOperationClaim<TSuccess> claim,
        int? taskId,
        TSuccess response,
        CancellationToken ct)
        where TSuccess : class =>
        FinishAsync(claim, taskId, response, WorkerOperationStatus.Succeeded, ct);

    public Task RejectAsync<TSuccess>(
        TaskOperationClaim<TSuccess> claim,
        int? taskId,
        ITaskFailed response,
        CancellationToken ct)
        where TSuccess : class =>
        FinishAsync(claim, taskId, response, WorkerOperationStatus.Rejected, ct);

    public async Task MarkFailureAsync<TSuccess>(
        TaskOperationClaim<TSuccess> claim,
        bool deadLettered,
        CancellationToken ct)
        where TSuccess : class
    {
        try
        {
            var now = DateTime.UtcNow;
            await db.WorkerOperations
                .Where(x => x.OperationId == claim.OperationId && x.LeaseToken == claim.LeaseToken)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(x => x.Status,
                        deadLettered ? WorkerOperationStatus.DeadLettered : WorkerOperationStatus.Retrying)
                    .SetProperty(x => x.LastUpdated, now)
                    .SetProperty(x => x.LeaseToken, (Guid?)null)
                    .SetProperty(x => x.LeaseUntil, (DateTime?)null), ct);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not update state for worker operation {OperationId}", claim.OperationId);
        }
    }

    private async Task FinishAsync<TSuccess>(
        TaskOperationClaim<TSuccess> claim,
        int? taskId,
        object response,
        WorkerOperationStatus status,
        CancellationToken ct)
        where TSuccess : class
    {
        var now = DateTime.UtcNow;
        var storedResponse = JsonSerializer.Serialize(new StoredOperationResponse(
            response.GetType().Name,
            JsonSerializer.SerializeToElement(response, response.GetType())));

        var updated = await db.WorkerOperations
            .Where(x => x.OperationId == claim.OperationId && x.LeaseToken == claim.LeaseToken)
            .ExecuteUpdateAsync(update => update
                .SetProperty(x => x.TaskId, taskId)
                .SetProperty(x => x.Status, status)
                .SetProperty(x => x.Response, storedResponse)
                .SetProperty(x => x.LastUpdated, now)
                .SetProperty(x => x.LeaseToken, (Guid?)null)
                .SetProperty(x => x.LeaseUntil, (DateTime?)null), ct);

        if (updated != 1)
            throw new InvalidOperationException("Lease задачи истёк до сохранения результата.");
    }

    private static TaskOperationClaim<TSuccess> ReadCompleted<TSuccess>(WorkerOperation operation)
        where TSuccess : class
    {
        if (string.IsNullOrWhiteSpace(operation.Response))
            throw new InvalidOperationException("У завершённой операции отсутствует сохранённый ответ.");

        var stored = JsonSerializer.Deserialize<StoredOperationResponse>(operation.Response)
                     ?? throw new InvalidOperationException("Не удалось прочитать сохранённый ответ операции.");

        if (stored.Type == typeof(TSuccess).Name)
        {
            var success = stored.Payload.Deserialize<TSuccess>()
                          ?? throw new InvalidOperationException("Не удалось восстановить успешный ответ операции.");
            return TaskOperationClaim<TSuccess>.Replayed(success);
        }

        ITaskFailed? failure = stored.Type switch
        {
            nameof(TaskNotFound) => stored.Payload.Deserialize<TaskNotFound>(),
            nameof(TaskColumnNotFound) => stored.Payload.Deserialize<TaskColumnNotFound>(),
            nameof(TaskUserNotFound) => stored.Payload.Deserialize<TaskUserNotFound>(),
            nameof(TaskNotInColumn) => stored.Payload.Deserialize<TaskNotInColumn>(),
            _ => null
        };

        return failure is not null
            ? TaskOperationClaim<TSuccess>.Replayed(failure)
            : throw new InvalidOperationException("Ключ запроса уже использован для другой операции.");
    }

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    private sealed record StoredOperationResponse(string Type, JsonElement Payload);
}

public sealed record TaskOperationClaim<TSuccess>(
    int OperationId,
    Guid LeaseToken,
    bool IsAcquired,
    TSuccess? Success,
    ITaskFailed? Failure)
    where TSuccess : class
{
    public static TaskOperationClaim<TSuccess> Acquired(int operationId, Guid leaseToken) =>
        new(operationId, leaseToken, true, null, null);

    public static TaskOperationClaim<TSuccess> Replayed(TSuccess success) =>
        new(0, Guid.Empty, false, success, null);

    public static TaskOperationClaim<TSuccess> Replayed(ITaskFailed failure) =>
        new(0, Guid.Empty, false, null, failure);
}

public static class TaskOperationResponseExtensions
{
    public static async Task<bool> RespondIfReplayedAsync<TSuccess>(
        this ConsumeContext context,
        TaskOperationClaim<TSuccess> claim)
        where TSuccess : class
    {
        if (claim.IsAcquired)
            return false;

        if (claim.Success is not null)
            await context.RespondAsync(claim.Success);
        else if (claim.Failure is not null)
            await context.RespondAsync(claim.Failure, claim.Failure.GetType());

        return true;
    }
}
