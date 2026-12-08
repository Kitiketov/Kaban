using System.Security.Cryptography;
using Kaban.Api.Features.Users.Presentation;
using Kaban.Realtime.Features.Boards;
using Kaban.Tests.Infrastructure.Factories;
using Kaban.Worker.Infrastructure.Database;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Kaban.Tests.Infrastructure.Fixtures;

internal sealed class KabanSystem : IAsyncDisposable
{
    private readonly TestDatabase _database = new();
    private ServiceFactory<KabanDatabaseContext>? _worker;
    private ServiceFactory<UsersController>? _api;
    private ServiceFactory<BoardHub>? _realtime;

    public Uri RealtimeAddress { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        var broker = new Uri(Environment.GetEnvironmentVariable("KABAN_TEST_RABBITMQ")!);
        var credentials = broker.UserInfo.Split(':', 2);
        if (credentials.Length != 2 || !broker.IsLoopback)
            throw new InvalidOperationException("System tests require an isolated loopback RabbitMQ URI with credentials.");

        var brokerAddress = new UriBuilder(broker) { Scheme = "rabbitmq", UserName = "", Password = "" };
        if (broker.IsDefaultPort)
            brokerAddress.Port = 5672;

        var settings = new Dictionary<string, string>
        {
            ["RabbitMq:Host"] = brokerAddress.Uri.AbsoluteUri,
            ["RabbitMq:Username"] = Uri.UnescapeDataString(credentials[0]),
            ["RabbitMq:Password"] = Uri.UnescapeDataString(credentials[1]),
            ["Auth:SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)),
            ["ConnectionStrings:DefaultConnection"] = _database.ConnectionString
        };

        _worker = new ServiceFactory<KabanDatabaseContext>(settings);
        _api = new ServiceFactory<UsersController>(settings);
        _realtime = new ServiceFactory<BoardHub>(settings);

        try
        {
            await _database.InitializeAsync();
            await CheckReadiness(_worker);
            await CheckReadiness(_api);
            RealtimeAddress = await CheckReadiness(_realtime);
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    public HttpClient CreateClient() => CreateClient(_api!);

    public async ValueTask DisposeAsync()
    {
        await using var database = _database;
        await using var worker = _worker;
        await using var api = _api;
        await using var realtime = _realtime;
    }

    private static HttpClient CreateClient<T>(WebApplicationFactory<T> factory) where T : class
    {
        var addresses = factory.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
        return new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(addresses.Addresses.Single()),
            Timeout = TimeSpan.FromSeconds(40)
        };
    }

    private static async Task<Uri> CheckReadiness<T>(WebApplicationFactory<T> factory) where T : class
    {
        factory.UseKestrel(0);
        using var client = CreateClient(factory);
        using var response = await client.GetAsync("/health/ready");
        response.EnsureSuccessStatusCode();
        return client.BaseAddress!;
    }
}
