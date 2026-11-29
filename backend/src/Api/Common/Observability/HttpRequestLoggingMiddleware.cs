using System.Diagnostics;
using Microsoft.AspNetCore.Routing;

namespace Kaban.Api.Common.Observability;

public sealed class HttpRequestLoggingMiddleware(
    RequestDelegate next,
    ILogger<HttpRequestLoggingMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path.StartsWithSegments("/health"))
        {
            await next(context);
            return;
        }

        var startedAt = Stopwatch.GetTimestamp();
        try
        {
            await next(context);
        }
        finally
        {
            var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "unmatched";
            var elapsedMilliseconds = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;

            logger.LogInformation(
                "HTTP {Method} {Route} responded {StatusCode} in {ElapsedMilliseconds} ms with trace {TraceId}",
                context.Request.Method,
                route,
                context.Response.StatusCode,
                elapsedMilliseconds,
                Activity.Current?.TraceId.ToString());
        }
    }
}
