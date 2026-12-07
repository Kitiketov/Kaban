using System.Text.Json;
using Kaban.Worker.Common.Observability;
using Kaban.Worker.Features.Boards;
using Kaban.Worker.Features.Tasks;
using Kaban.Worker.Features.Teams;
using Kaban.Worker.Infrastructure.Database;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Enrichers.Span;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace Kaban.Worker;

public static class WorkerServiceRegistration
{
    public static void AddWorkerLogging(this WebApplicationBuilder builder)
    {
        var serviceName = Environment.GetEnvironmentVariable("OTEL_SERVICE_NAME") ?? builder.Environment.ApplicationName;
        var otlpEndpoint = Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT") ?? "http://localhost:4318";

        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Information);
        builder.Services.AddSerilog((_, loggerConfiguration) => loggerConfiguration
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.EntityFrameworkCore.Database.Command", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .Enrich.WithSpan()
            .Enrich.With(new ActivityCorrelationIdEnricher())
            .WriteTo.Console(new RenderedCompactJsonFormatter())
            .WriteTo.OpenTelemetry(options =>
            {
                options.Endpoint = otlpEndpoint;
                options.Protocol = Serilog.Sinks.OpenTelemetry.OtlpProtocol.HttpProtobuf;
                options.ResourceAttributes = new Dictionary<string, object> { ["service.name"] = serviceName };
            }));
        builder.Logging.Configure(options =>
            options.ActivityTrackingOptions = ActivityTrackingOptions.TraceId
                                              | ActivityTrackingOptions.SpanId
                                              | ActivityTrackingOptions.ParentId);
    }

    public static void AddWorkerTelemetry(this WebApplicationBuilder builder)
    {
        var serviceName = Environment.GetEnvironmentVariable("OTEL_SERVICE_NAME") ?? builder.Environment.ApplicationName;

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithTracing(tracing => tracing
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddSource("MassTransit")
                .AddNpgsql()
                .AddOtlpExporter())
            .WithMetrics(metrics => metrics
                .AddView("task_processing_duration", new ExplicitBucketHistogramConfiguration
                {
                    Boundaries = [0.005, 0.01, 0.025, 0.05, 0.075, 0.1, 0.25, 0.5, 0.75, 1, 2.5, 5, 7.5, 10, 30]
                })
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddMeter("MassTransit")
                .AddMeter("Npgsql")
                .AddMeter("Kaban.Worker.Messaging")
                .AddOtlpExporter());
    }

    public static void AddWorkerFeatureServices(this IServiceCollection services)
    {
        services.AddScoped<TeamAccess>();
        services.AddScoped<BoardAccess>();
        services.AddScoped<TaskRankService>();
        services.AddScoped<TaskOperationTracker>();
    }

    public static void AddWorkerDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<KabanDatabaseContext>(options => options
            .UseNpgsql(configuration.GetConnectionString("DefaultConnection"))
            .UseSnakeCaseNamingConvention());
    }

    public static void AddWorkerMessaging(this IServiceCollection services)
    {
        services.AddMassTransit(x =>
        {
            x.AddConsumers(typeof(Program).Assembly);
            x.UsingRabbitMq((context, cfg) =>
            {
                var rabbitConfig = context.GetRequiredService<IConfiguration>().GetSection("RabbitMq");
                var host = rabbitConfig["Host"] ?? "localhost";
                var username = rabbitConfig["Username"] ?? "kaban";
                var password = rabbitConfig["Password"] ?? "local_dev_password";

                cfg.Host(host, hostConfig =>
                {
                    hostConfig.Username(username);
                    hostConfig.Password(password);
                });

                cfg.UseMessageRetry(retry =>
                {
                    retry.Intervals(Enumerable.Repeat(
                        TimeSpan.FromMilliseconds(200), TaskOperationTracker.MaxRetryAttempts).ToArray());
                    retry.Ignore<ArgumentException>();
                    retry.Ignore<JsonException>();
                });
                cfg.UseConsumeFilter(typeof(WorkerConsumeObservabilityFilter<>), context);
                cfg.ConfigureEndpoints(context);
            });
        });
    }
}
