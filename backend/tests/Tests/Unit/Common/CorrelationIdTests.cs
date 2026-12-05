using System.Diagnostics;
using Kaban.Api.Common.Observability;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kaban.Tests.Unit.Common;

[Trait("Category", "Unit")]
[Trait("TestId", "UNIT-COMMON-001")]
public sealed class CorrelationIdTests
{
    [Theory]
    [InlineData("client-01_test.trace", true)]
    [InlineData("client id", false)]
    [InlineData("клиент", false)]
    [InlineData("", false)]
    public async Task HeaderIsPreservedOnlyWhenValid(string supplied, bool valid)
    {
        using var activity = new Activity("test-request").SetIdFormat(ActivityIdFormat.W3C).Start();
        var context = new DefaultHttpContext();
        context.Request.Headers[CorrelationIdMiddleware.HeaderName] = supplied;
        var expected = valid ? supplied : activity.TraceId.ToString();
        var middleware = new CorrelationIdMiddleware(ctx =>
        {
            Assert.Equal(expected, ctx.Response.Headers[CorrelationIdMiddleware.HeaderName].ToString());
            Assert.Equal(expected, Activity.Current?.GetBaggageItem("correlation.id"));
            return Task.CompletedTask;
        }, NullLogger<CorrelationIdMiddleware>.Instance);
        await middleware.InvokeAsync(context);
    }

    [Theory]
    [InlineData(64, true)]
    [InlineData(65, false)]
    public async Task CorrelationIdLengthBoundary(int length, bool valid)
    {
        var ambient = Activity.Current;
        try
        {
            Activity.Current = null;
            var value = new string('a', length);
            var context = new DefaultHttpContext();
            context.Request.Headers[CorrelationIdMiddleware.HeaderName] = value;
            var middleware = new CorrelationIdMiddleware(_ => Task.CompletedTask,
                NullLogger<CorrelationIdMiddleware>.Instance);
            await middleware.InvokeAsync(context);
            var actual = context.Response.Headers[CorrelationIdMiddleware.HeaderName].ToString();
            if (valid)
                Assert.Equal(value, actual);
            else
                Assert.True(Guid.TryParseExact(actual, "N", out _));
        }
        finally
        {
            Activity.Current = ambient;
        }
    }
}
