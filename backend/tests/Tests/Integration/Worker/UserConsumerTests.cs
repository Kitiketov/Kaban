using Contracts.Features.Users.Common;
using Contracts.Features.Users.Get;
using Contracts.Features.Users.GetCredentials;
using Contracts.Features.Users.Register;
using Contracts.Features.Users.Search;
using Kaban.Tests.Infrastructure.Fixtures;
using Kaban.Worker.Features.Users;
using MassTransit;
using MassTransit.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using UserEntity = Kaban.Worker.Features.Users.Domain.Users;

namespace Kaban.Tests.Integration.Worker;

[Trait("Category", "Integration")]
public sealed class UserConsumerTests : IAsyncLifetime
{
    private readonly TestDatabase _database = new();
    private ITestHarness _harness = null!;
    private ServiceProvider? _provider;
    private int _actor;

    public async Task InitializeAsync()
    {
        try
        {
            await _database.InitializeAsync();
            await using var db = _database.OpenContext();
            var user = new UserEntity { Name = "Alpha QA", Email = "alpha@example.test", HashedPassword = "seeded-test-hash" };
            db.Users.AddRange(user,
                new UserEntity { Name = "Beta", Email = "beta-qa@example.test", HashedPassword = "seeded-test-hash" },
                new UserEntity { Name = "Control", Email = "control@example.test", HashedPassword = "seeded-test-hash" });
            await db.SaveChangesAsync();
            _actor = user.Id;

            _provider = WorkerHarness.Build(_database, typeof(SearchUsersConsumer), typeof(GetUserConsumer),
                typeof(GetCredentialsConsumer), typeof(RegisterUserConsumer));
            _harness = _provider.GetRequiredService<ITestHarness>();
            await _harness.Start();
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    public async Task DisposeAsync()
    {
        await using var database = _database;
        await using var provider = _provider;
    }

    [PostgresFact]
    [Trait("TestId", "INT-USER-001")]
    public async Task UserSearchMatchesNameAndEmailCaseInsensitivelyAndAppliesLimit()
    {
        var client = Client<SearchUsersRequest>();
        var result = await client.GetResponse<SearchUsersSuccess>(new SearchUsersRequest(_actor, " QA ", 2));
        Assert.Equal(new[] { "alpha@example.test", "beta-qa@example.test" }, result.Message.Users.Select(x => x.Email));
        var limited = await client.GetResponse<SearchUsersSuccess>(new SearchUsersRequest(_actor, "QA", 1));
        Assert.Equal(_actor, Assert.Single(limited.Message.Users).Id);
        var empty = await client.GetResponse<SearchUsersSuccess>(new SearchUsersRequest(_actor, "no match", 100));
        Assert.Empty(empty.Message.Users);
        var missing = await client.GetResponse<UserFailure>(new SearchUsersRequest(int.MaxValue, "qa", 10));
        Assert.Equal("unauthorized", missing.Message.Code);
    }

    [PostgresFact]
    [Trait("TestId", "INT-USER-002")]
    public async Task WorkerRejectsInvalidSearchContractBeforeReading()
    {
        var requests = new[]
        {
            new SearchUsersRequest(0, "qa", 1),
            new SearchUsersRequest(_actor, " ", 1),
            new SearchUsersRequest(_actor, new string('a', 321), 1),
            new SearchUsersRequest(_actor, "qa", 0),
            new SearchUsersRequest(_actor, "qa", 101)
        };
        foreach (var request in requests)
        {
            var failed = await Client<SearchUsersRequest>().GetResponse<UserFailure>(request);
            Assert.Equal("invalid_request", failed.Message.Code);
        }
    }

    [PostgresFact]
    [Trait("TestId", "INT-USER-003")]
    public async Task CredentialLookupNormalizesEmailAndDoesNotDistinguishUnknownAndInvalidInputs()
    {
        var client = Client<GetCredentialsRequest>();
        var credentials = await client.GetResponse<GetCredentialsSuccess>(new GetCredentialsRequest("ALPHA@example.test"));
        Assert.Equal(_actor, credentials.Message.UserId);
        Assert.Equal("seeded-test-hash", credentials.Message.PasswordHash);
        foreach (var input in new[] { "  ", new string('a', 321), "malformed", "unknown@example.test" })
        {
            var failed = await client.GetResponse<UserFailure>(new GetCredentialsRequest(input));
            Assert.Equal("invalid_credentials", failed.Message.Code);
        }
        var userMissing = await Client<GetUserRequest>().GetResponse<UserFailure>(new GetUserRequest(int.MaxValue));
        Assert.Equal("not_found", userMissing.Message.Code);
    }

    [PostgresFact]
    [Trait("TestId", "INT-USER-004")]
    public async Task InvalidRegistrationContractsDoNotWriteUsers()
    {
        var valid = new RegisterUserRequest("new@example.test", "Test User", "seeded-test-hash");
        var invalid = new[]
        {
            valid with { Name = " " },
            valid with { Name = new string('a', 65) },
            valid with { Email = " " },
            valid with { Email = new string('a', 321) },
            valid with { Email = "malformed" },
            valid with { Email = "Example User <new@example.test>" },
            valid with { Email = "NEW@example.test" },
            valid with { PasswordHash = " " },
            valid with { PasswordHash = new string('a', 256) }
        };
        foreach (var request in invalid)
        {
            var result = await Client<RegisterUserRequest>().GetResponse<UserFailure>(request);
            Assert.Equal("invalid_request", result.Message.Code);
        }
        await using var db = _database.OpenContext();
        Assert.Equal(3, await db.Users.CountAsync());
    }

    private IRequestClient<T> Client<T>() where T : class =>
        _harness.GetRequestClient<T>();
}
