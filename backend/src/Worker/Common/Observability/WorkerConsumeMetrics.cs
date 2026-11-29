using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Kaban.Worker.Common.Observability;

public static class WorkerConsumeMetrics
{
    private static readonly Meter Meter = new("Kaban.Worker.Messaging");
    private static long _pendingTasks;

    private static readonly ObservableGauge<long> PendingTasks = Meter.CreateObservableGauge(
        "task_pending_total",
        () => Interlocked.Read(ref _pendingTasks),
        unit: "{task}",
        description: "Messages currently being processed by Worker consumers.");

    private static readonly Counter<long> ProcessedTasks = Meter.CreateCounter<long>(
        "task_processed",
        unit: "{task}",
        description: "Worker message processing attempts, tagged by processing outcome.");

    private static readonly Histogram<double> ProcessingDuration = Meter.CreateHistogram<double>(
        "task_processing_duration",
        unit: "s",
        description: "Time spent processing a message by a Worker consumer.");

    public static ProcessingScope Track(string messageType) => new(messageType);

    public sealed class ProcessingScope : IDisposable
    {
        private readonly string _messageType;
        private readonly long _startedAt = Stopwatch.GetTimestamp();
        private string _processingOutcome = "fault";
        private int _disposed;

        internal ProcessingScope(string messageType)
        {
            _messageType = messageType;
            Interlocked.Increment(ref _pendingTasks);
        }

        public void Complete(string processingOutcome) => _processingOutcome = processingOutcome;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            Interlocked.Decrement(ref _pendingTasks);
            var tags = new TagList
            {
                { "message_type", _messageType },
                { "processing_outcome", _processingOutcome }
            };

            ProcessedTasks.Add(1, tags);
            ProcessingDuration.Record(Stopwatch.GetElapsedTime(_startedAt).TotalSeconds, tags);
        }
    }
}
