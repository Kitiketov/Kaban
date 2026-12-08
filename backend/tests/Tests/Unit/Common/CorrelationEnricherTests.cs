using System.Diagnostics;
using Moq;
using Serilog.Core;
using Serilog.Events;
using Serilog.Parsing;
using Xunit;
using ApiEnricher = Kaban.Api.Common.Observability.ActivityCorrelationIdEnricher;
using RealtimeEnricher = Kaban.Realtime.Observability.ActivityCorrelationIdEnricher;
using WorkerEnricher = Kaban.Worker.Common.Observability.ActivityCorrelationIdEnricher;

namespace Kaban.Tests.Unit.Common;

[Trait("Category", "Unit")]
[Trait("TestId", "UNIT-COMMON-002")]
public sealed class CorrelationEnricherTests
{
    [Theory]
    [InlineData("api", "client-4_zone.a", true)]
    [InlineData("worker", "client-4_zone.a", true)]
    [InlineData("realtime", "client-4_zone.a", true)]
    [InlineData("api", "invalid value", false)]
    [InlineData("worker", "invalid value", false)]
    [InlineData("realtime", "invalid value", false)]
    [InlineData("api", "", false)]
    [InlineData("worker", "", false)]
    [InlineData("realtime", "", false)]
    public void ServicesUseTheSameCorrelationBaggageAndTraceFallback(string service, string baggage, bool valid)
    {
        using var activity = new Activity("test-message").SetIdFormat(ActivityIdFormat.W3C).Start();
        activity.SetBaggage("correlation.id", baggage);
        var expected = valid ? baggage : activity.TraceId.ToString();
        var message = NewMessage();
        var factory = new Mock<ILogEventPropertyFactory>(MockBehavior.Strict);
        factory.Setup(x => x.CreateProperty("CorrelationId", expected, false))
            .Returns(new LogEventProperty("CorrelationId", new ScalarValue(expected)));

        ForService(service).Enrich(message, factory.Object);

        Assert.Equal(expected, Assert.IsType<ScalarValue>(message.Properties["CorrelationId"]).Value);
    }

    [Theory]
    [InlineData("api")]
    [InlineData("worker")]
    [InlineData("realtime")]
    public void MissingActivityDoesNotAddCorrelationToBackgroundLogs(string service)
    {
        var previous = Activity.Current;
        try
        {
            Activity.Current = null;
            var message = NewMessage();
            var factory = new Mock<ILogEventPropertyFactory>(MockBehavior.Strict);

            ForService(service).Enrich(message, factory.Object);

            Assert.Empty(message.Properties);
        }
        finally
        {
            Activity.Current = previous;
        }
    }

    private static ILogEventEnricher ForService(string service) => service switch
    {
        "api" => new ApiEnricher(),
        "worker" => new WorkerEnricher(),
        "realtime" => new RealtimeEnricher(),
        _ => throw new ArgumentOutOfRangeException(nameof(service))
    };

    private static LogEvent NewMessage() =>
        new(DateTimeOffset.UnixEpoch, LogEventLevel.Information, null, new MessageTemplate("event", []), []);
}
