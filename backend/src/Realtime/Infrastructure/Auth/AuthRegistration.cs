using System.Text;
using Kaban.Realtime.Features.Boards;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace Kaban.Realtime.Infrastructure.Auth;

public static class AuthRegistration
{
    public static IServiceCollection AddRealtimeAuth(this IServiceCollection services, IConfiguration configuration)
    {
        var auth = configuration.GetSection("Auth");
        var signingKey = auth["SigningKey"] ?? throw new InvalidOperationException("Auth:SigningKey is required.");
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            options.MapInboundClaims = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = auth["Issuer"] ?? "kaban",
                ValidAudience = auth["Audience"] ?? "kaban-client",
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                ValidateLifetime = true,
                ClockSkew = TimeSpan.Zero
            };
            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    if (context.Request.Path == BoardHub.Route && context.HttpContext.WebSockets.IsWebSocketRequest)
                        context.Token = context.Request.Query["access_token"];
                    return Task.CompletedTask;
                }
            };
        });
        services.AddAuthorizationBuilder().AddDefaultPolicy("Access", policy =>
            policy.RequireAuthenticatedUser().RequireClaim("token_type", "access"));

        return services;
    }
}
