using System.Diagnostics;
using MassTransit;

namespace Kaban.Worker.Common.Observability;

public sealed class WorkerConsumeObservabilityFilter<TMessage>(
    ILogger<WorkerConsumeObservabilityFilter<TMessage>> logger)
    : IFilter<ConsumeContext<TMessage>>
    where TMessage : class
{
    public async Task Send(ConsumeContext<TMessage> context, IPipe<ConsumeContext<TMessage>> next)
    {
        using var processing = WorkerConsumeMetrics.Track(typeof(TMessage).Name);
        using var logScope = BeginCorrelationScope(context);

        try
        {
            await next.Send(context);
            processing.Complete("completed");
        }
        catch
        {
            processing.Complete("fault");
            throw;
        }
    }

    public void Probe(ProbeContext context)
    {
        context.CreateFilterScope("workerConsumeObservability");
    }

    private IDisposable? BeginCorrelationScope(ConsumeContext<TMessage> context)
    {
        var correlationId = Activity.Current?.GetBaggageItem("correlation.id")
                            ?? context.CorrelationId?.ToString()
                            ?? Activity.Current?.TraceId.ToString()
                            ?? context.MessageId?.ToString();

        return correlationId is null
            ? null
            : logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId });
    }
}
