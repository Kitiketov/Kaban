using Kaban.Api.Common.Exceptions;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Kaban.Tests.Unit.Common;

[Trait("Category", "Unit")]
[Trait("TestId", "UNIT-API-001")]
public sealed class OperationErrorTests
{
    [Theory]
    [InlineData("team_not_found", 404)]
    [InlineData("user_not_found", 404)]
    [InlineData("member_not_found", 404)]
    [InlineData("role_not_found", 404)]
    [InlineData("member_conflict", 409)]
    [InlineData("role_conflict", 409)]
    [InlineData("last_member", 409)]
    [InlineData("not_a_member", 403)]
    [InlineData("invalid_request", 400)]
    public Task TeamFailuresHaveStableHttpStatuses(string code, int status) =>
        AssertStatus(new TeamOperationExceptionHandler(), new TeamOperationException(code), status);

    [Theory]
    [InlineData("not_found", 404)]
    [InlineData("invalid_credentials", 401)]
    [InlineData("unauthorized", 401)]
    [InlineData("email_conflict", 409)]
    [InlineData("invalid_request", 400)]
    public Task UserFailuresHaveStableHttpStatuses(string code, int status) =>
        AssertStatus(new UserOperationExceptionHandler(), new UserOperationException(code), status);

    [Fact]
    public async Task ForeignExceptionsCanReachTheNextHandler()
    {
        var context = new DefaultHttpContext();
        var exception = new InvalidOperationException("Unexpected code path");
        Assert.False(await new TeamOperationExceptionHandler().TryHandleAsync(context, exception, default));
        Assert.False(await new UserOperationExceptionHandler().TryHandleAsync(context, exception, default));
    }

    private static async Task AssertStatus(IExceptionHandler handler, Exception exception, int status)
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var body = new MemoryStream();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Response.Body = body;

        Assert.True(await handler.TryHandleAsync(context, exception, default));
        Assert.Equal(status, context.Response.StatusCode);
        Assert.StartsWith("application/problem+json", context.Response.ContentType);
        Assert.True(body.Length > 0);
    }
}
