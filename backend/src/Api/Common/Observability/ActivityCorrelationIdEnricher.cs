using System.Diagnostics;
using Serilog.Core;
using Serilog.Events;

namespace Kaban.Api.Common.Observability;

public sealed class ActivityCorrelationIdEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        var activity = Activity.Current;
        var correlationId = IsValid(activity?.GetBaggageItem("correlation.id"))
            ? activity!.GetBaggageItem("correlation.id")
            : activity?.TraceId.ToString();

        if (correlationId is not null)
        {
            logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("CorrelationId", correlationId));
        }
    }

    private static bool IsValid(string? value) => value is { Length: > 0 and <= 64 }
        && value.All(static character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');
}
