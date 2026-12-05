using Kaban.Worker;
using Kaban.Worker.Common.Observability;
using Kaban.Worker.Infrastructure.Database;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kaban.Tests.Infrastructure.Fixtures;

internal static class WorkerHarness
{
    public static ServiceProvider Build(TestDatabase database, params Type[] consumers)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWorkerFeatureServices();
        services.AddDbContext<KabanDatabaseContext>(builder => builder.UseNpgsql(database.ConnectionString)
            .UseSnakeCaseNamingConvention());
        services.AddMassTransitTestHarness(registration =>
        {
            registration.SetTestTimeouts(testTimeout: TimeSpan.FromSeconds(15), testInactivityTimeout: TimeSpan.FromSeconds(2));
            registration.AddConsumers(consumers);
            registration.UsingInMemory((context, bus) =>
            {
                bus.UseConsumeFilter(typeof(WorkerConsumeObservabilityFilter<>), context);
                bus.ConfigureEndpoints(context);
            });
        });
        return services.BuildServiceProvider(true);
    }
}
