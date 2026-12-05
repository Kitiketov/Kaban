using System.Diagnostics;
using System.Diagnostics.Metrics;
using Kaban.Worker.Common.Observability;
using MassTransit;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Kaban.Tests.Unit.Common;

[Trait("Category", "Unit")]
[Trait("TestId", "UNIT-OBS-001")]
public sealed class WorkerObservabilityTests
{
    [Theory]
    [InlineData("baggage")]
    [InlineData("correlation")]
    [InlineData("trace")]
    [InlineData("message")]
    [InlineData("none")]
    public async Task CorrelationPrecedenceFollowsTheIncomingMessageMetadata(string source)
    {
        var ambient = Activity.Current;
        Activity.Current = null;
        try
        {
            using var activity = source is "trace" or "baggage"
                ? new Activity("test-consume").SetIdFormat(ActivityIdFormat.W3C).Start()
                : null;
            var messageId = source == "none" ? (Guid?)null : Guid.NewGuid();
            var correlationId = source is "baggage" or "correlation" ? Guid.NewGuid() : (Guid?)null;
            if (source == "baggage")
                activity!.SetBaggage("correlation.id", "parent-correlation");
            var expected = source switch
            {
                "baggage" => "parent-correlation",
                "trace" => activity!.TraceId.ToString(),
                "correlation" => correlationId.ToString(),
                "message" => messageId.ToString(),
                _ => null
            };
            var context = Mock.Of<ConsumeContext<ObservationMessage>>(x => x.MessageId == messageId && x.CorrelationId == correlationId);
            var next = new Mock<IPipe<ConsumeContext<ObservationMessage>>>(MockBehavior.Strict);
            next.Setup(x => x.Send(context)).Returns(Task.CompletedTask);
            var logger = new Mock<ILogger<WorkerConsumeObservabilityFilter<ObservationMessage>>>(MockBehavior.Strict);
            if (expected is not null)
                logger.Setup(x => x.BeginScope(It.Is<Dictionary<string, object>>(scope => scope["CorrelationId"].Equals(expected))))
                    .Returns(Mock.Of<IDisposable>());

            var filter = new WorkerConsumeObservabilityFilter<ObservationMessage>(logger.Object);
            await filter.Send(context, next.Object);

            next.VerifyAll();
            logger.VerifyAll();
            if (expected is null)
                logger.VerifyNoOtherCalls();
        }
        finally
        {
            Activity.Current = ambient;
        }
    }

    [Fact]
    public async Task FaultsAreCountedAndTheOriginalExceptionReachesMassTransit()
    {
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, instance) =>
        {
            if (instrument.Meter.Name == "Kaban.Worker.Messaging" && instrument.Name == "task_processed")
                instance.EnableMeasurementEvents(instrument);
        };
        var outcomes = new List<string>();
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            string? type = null;
            string? outcome = null;
            foreach (var tag in tags)
            {
                if (tag.Key == "message_type")
                    type = (string)tag.Value!;
                if (tag.Key == "processing_outcome")
                    outcome = (string)tag.Value!;
            }
            if (type == nameof(FaultMetricMessage) && value == 1 && outcome is not null)
                outcomes.Add(outcome);
        });
        listener.Start();
        var context = Mock.Of<ConsumeContext<FaultMetricMessage>>();
        var next = new Mock<IPipe<ConsumeContext<FaultMetricMessage>>>();
        var original = new InvalidOperationException("test consumer fault");
        next.Setup(x => x.Send(context)).ThrowsAsync(original);
        var filter = new WorkerConsumeObservabilityFilter<FaultMetricMessage>(
            NullLogger<WorkerConsumeObservabilityFilter<FaultMetricMessage>>.Instance);

        Assert.Same(original, await Assert.ThrowsAsync<InvalidOperationException>(() => filter.Send(context, next.Object)));
        var scope = WorkerConsumeMetrics.Track(nameof(FaultMetricMessage));
        scope.Complete("completed");
        scope.Dispose();
        scope.Dispose();

        Assert.Equal(new[] { "fault", "completed" }, outcomes);
    }

    public sealed record ObservationMessage;
    public sealed record FaultMetricMessage;
}
