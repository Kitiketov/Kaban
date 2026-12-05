using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Kaban.Api.Features.Auth.Infrastructure;
using Kaban.Api.Features.Tasks.Presentation;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Moq;
using Xunit;
using CreateMessage = Contracts.Features.Tasks.Create.CreateTaskRequest;

namespace Kaban.Tests.Integration.Api;

[Trait("Category", "Integration")]
[Trait("TestId", "INT-API-001")]
public sealed class TaskEndpointTests
{
    [Fact]
    public async Task InvalidTaskReturnsValidationProblemWithoutSendingAMessage()
    {
        using var factory = new TaskApiFactory();
        using var client = factory.CreateClient();
        var token = factory.Services.GetRequiredService<TokenService>().Create(7).AccessToken;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var reply = await client.PostAsJsonAsync("/api/kanbans/1/tasks",
            new { Name = " ", Priority = 5, ColumnId = 0 });

        Assert.Equal(HttpStatusCode.BadRequest, reply.StatusCode);
        var problem = await reply.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ValidationProblemDetails>();
        var errors = problem?.Errors;
        Assert.NotNull(errors);
        Assert.Contains("Name", errors.Keys);
        Assert.Contains("Priority", errors.Keys);
        Assert.Contains("ColumnId", errors.Keys);
        factory.Messaging.VerifyNoOtherCalls();
    }

    private sealed class TaskApiFactory : WebApplicationFactory<TasksController>
    {
        public Mock<IRequestClient<CreateMessage>> Messaging { get; } = new(MockBehavior.Strict);

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("Auth:SigningKey", Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IHostedService>();
                services.AddSingleton(Messaging.Object);
            });
        }
    }
}
