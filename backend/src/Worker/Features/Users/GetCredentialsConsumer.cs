using System.Net.Mail;
using Contracts.Features.Users.Common;
using Contracts.Features.Users.GetCredentials;
using Kaban.Worker.Infrastructure.Database;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using UserEntity = Kaban.Worker.Infrastructure.Database.Domain.Users;

namespace Kaban.Worker.Features.Users;

public sealed class GetCredentialsConsumer(
    KabanDatabaseContext db,
    ILogger<GetCredentialsConsumer> logger) : IConsumer<GetCredentialsRequest>
{
    public async Task Consume(ConsumeContext<GetCredentialsRequest> context)
    {
        var email = context.Message.Email;
        if (string.IsNullOrWhiteSpace(email) || email.Length > 320 || !MailAddress.TryCreate(email, out _))
        {
            await context.RespondAsync(new UserFailure("invalid_credentials"));
            logger.LogInformation("Credential lookup rejected: email format is invalid");
            return;
        }

        var credentials = await db.Set<UserEntity>().AsNoTracking()
            .Where(x => x.Email == email.Trim().ToLowerInvariant())
            .Select(x => new GetCredentialsSuccess(x.Id, x.HashedPassword))
            .SingleOrDefaultAsync(context.CancellationToken);
        if (credentials is null)
        {
            await context.RespondAsync(new UserFailure("invalid_credentials"));
            logger.LogInformation("Credential lookup rejected: credentials were not found");
        }
        else
        {
            await context.RespondAsync(credentials);
            logger.LogInformation("Loaded credentials for authentication for user {UserId}", credentials.UserId);
        }
    }
}