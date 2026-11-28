using Kaban.Api.Common;
using Kaban.Api.Common.Exceptions;
using Kaban.Api.Common.Observability;
using Kaban.Api.Features.Auth.Infrastructure;
using MassTransit;
using Microsoft.OpenApi;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Enrichers.Span;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace Kaban.Api;

public static class ApiServiceRegistration
{
    public static void AddApiLogging(this WebApplicationBuilder builder)
    {
        var serviceName = Environment.GetEnvironmentVariable("OTEL_SERVICE_NAME") ?? builder.Environment.ApplicationName;
        var otlpEndpoint = Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT") ?? "http://localhost:4318";
        var services = builder.Services;

        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Information);
        services.AddSerilog((_, loggerConfiguration) => loggerConfiguration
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

    public static void AddApiTelemetry(this WebApplicationBuilder builder)
    {
        var serviceName = Environment.GetEnvironmentVariable("OTEL_SERVICE_NAME") ?? builder.Environment.ApplicationName;

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithTracing(tracing => tracing
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddSource("MassTransit")
                .AddOtlpExporter())
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddMeter("MassTransit")
                .AddOtlpExporter());
    }

    public static void AddApiControllersAndSwagger(this IServiceCollection services)
    {
        services.AddControllers();
        services.AddEndpointsApiExplorer();
        AddSwagger(services);
    }

    private static void AddSwagger(IServiceCollection services)
    {
        services.AddSwaggerGen(options =>
        {
            options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                Description =
                    "Paste the accessToken without the Bearer prefix. For POST /api/auth/tokens/refresh, use the refreshToken instead."
            });
            options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("Bearer", document)] = []
            });
            options.OperationFilter<BearerSecurityOperationFilter>();
        });
    }

    public static void AddApiExceptionHandling(this IServiceCollection services)
    {
        services.AddProblemDetails();
        services.AddExceptionHandler<MessagingExceptionHandler>();
        services.AddCustomExceptionHandlers();
    }

    public static void AddApiAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddKabanAuth(configuration);
    }

    public static void AddApiRateLimiter(this IServiceCollection services)
    {
        services.AddRateLimiter(options => { options.RejectionStatusCode = StatusCodes.Status429TooManyRequests; });
    }

    public static void AddApiMessaging(this IServiceCollection services)
    {
        services.AddMassTransit(x =>
        {
            x.UsingRabbitMq((context, cfg) =>
            {
                var rabbitConfig = context.GetRequiredService<IConfiguration>().GetSection("RabbitMq");

                cfg.Host(rabbitConfig["Host"] ?? "localhost", host =>
                {
                    host.Username(rabbitConfig["Username"] ?? "kaban");
                    host.Password(rabbitConfig["Password"] ?? "local_dev_password");
                });
            });
        });
    }

}
