using System.Diagnostics;

namespace Kaban.Api.Common.Observability;

public sealed class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
    public const string HeaderName = "X-Correlation-ID";
    private const string BaggageKey = "correlation.id";

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = GetCorrelationId(context.Request.Headers[HeaderName].ToString())
                            ?? Activity.Current?.TraceId.ToString()
                            ?? Guid.NewGuid().ToString("N");

        context.Response.Headers[HeaderName] = correlationId;
        Activity.Current?.SetBaggage(BaggageKey, correlationId);

        using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId }))
        {
            await next(context);
        }
    }

    private static string? GetCorrelationId(string value)
    {
        if (value.Length is 0 or > 64)
        {
            return null;
        }

        return value.All(static character => char.IsAsciiLetterOrDigit(character)
                                             || character is '-' or '_' or '.')
            ? value
            : null;
    }
}
