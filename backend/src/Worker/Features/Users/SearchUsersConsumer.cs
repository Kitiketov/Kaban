using Contracts.Features.Users.Common;
using Contracts.Features.Users.Search;
using Kaban.Worker.Infrastructure.Database;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using UserEntity = Kaban.Worker.Infrastructure.Database.Domain.Users;

namespace Kaban.Worker.Features.Users;

public sealed class SearchUsersConsumer(
    KabanDatabaseContext db,
    ILogger<SearchUsersConsumer> logger) : IConsumer<SearchUsersRequest>
{
    public async Task Consume(ConsumeContext<SearchUsersRequest> context)
    {
        var request = context.Message;
        if (request.ActorId <= 0 || string.IsNullOrWhiteSpace(request.Query) ||
            request.Query.Length > 320 || request.Limit is < 1 or > 100)
        {
            await context.RespondAsync(new UserFailure("invalid_request"));
            logger.LogWarning("User search rejected: request data is invalid");
            return;
        }

        var users = db.Set<UserEntity>().AsNoTracking();
        if (!await users.AnyAsync(x => x.Id == request.ActorId, context.CancellationToken))
        {
            await context.RespondAsync(new UserFailure("unauthorized"));
            logger.LogWarning("User search rejected: requester {ActorId} was not found", request.ActorId);
            return;
        }

        var query = request.Query.Trim().ToLowerInvariant();
        var results = await users.Where(x => x.Name.ToLower().Contains(query) || x.Email.ToLower().Contains(query))
            .OrderBy(x => x.Name).ThenBy(x => x.Id).Take(request.Limit)
            .Select(x => new UserSuccess(x.Id, x.Name, x.Email)).ToArrayAsync(context.CancellationToken);
        await context.RespondAsync(new SearchUsersSuccess(results));
        logger.LogInformation("User search returned {ResultCount} results for requester {ActorId}",
            results.Length, request.ActorId);
    }
}