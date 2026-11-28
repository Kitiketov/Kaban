using Contracts.Features.Users.Common;
using Contracts.Features.Users.Get;
using Kaban.Worker.Infrastructure.Database;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using UserEntity = Kaban.Worker.Infrastructure.Database.Domain.Users;

namespace Kaban.Worker.Features.Users;

public sealed class GetUserConsumer(
    KabanDatabaseContext db,
    ILogger<GetUserConsumer> logger) : IConsumer<GetUserRequest>
{
    public async Task Consume(ConsumeContext<GetUserRequest> context)
    {
        var user = await db.Set<UserEntity>().AsNoTracking().Where(x => x.Id == context.Message.UserId)
            .Select(x => new UserSuccess(x.Id, x.Name, x.Email)).SingleOrDefaultAsync(context.CancellationToken);
        if (user is null)
        {
            await context.RespondAsync(new UserFailure("not_found"));
            logger.LogInformation("User {UserId} was not found", context.Message.UserId);
        }
        else
        {
            await context.RespondAsync(user);
            logger.LogInformation("Loaded user {UserId}", user.Id);
        }
    }
}