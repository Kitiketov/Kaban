namespace Kaban.Worker.Features.Tasks.Domain;

public sealed class WorkerOperation
{
    public int OperationId { get; set; }
    public int RequestId { get; set; }
    public int? TaskId { get; set; }
    public WorkerOperationStatus Status { get; set; }
    public int Attempts { get; set; }
    public DateTime LastUpdated { get; set; }
    public Guid? LeaseToken { get; set; }
    public DateTime? LeaseUntil { get; set; }
    public string? Response { get; set; }
    public Tasks? Task { get; set; }
}

public enum WorkerOperationStatus
{
    Processing,
    Retrying,
    Succeeded,
    Rejected,
    DeadLettered
}
