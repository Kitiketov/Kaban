using Contracts.Features.Boards.CheckAccess;
using Kaban.Realtime.Features.Boards;
using MassTransit;

namespace Kaban.Realtime.Infrastructure.Messaging;

public static class MessagingRegistration
{
    public static IServiceCollection AddRealtimeMessaging(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddMassTransit(registration =>
        {
            registration.AddConsumer<BoardChangedConsumer>();
            registration.AddRequestClient<CheckBoardAccessRequest>(RequestTimeout.After(s: 5));
            registration.UsingRabbitMq((context, cfg) =>
            {
                var rabbit = configuration.GetSection("RabbitMq");
                cfg.Host(rabbit["Host"] ?? "localhost", host =>
                {
                    host.Username(rabbit["Username"] ?? "kaban");
                    host.Password(rabbit["Password"] ?? "local_dev_password");
                });
                cfg.ConfigureEndpoints(context);
            });
        });

        return services;
    }
}
