using Kaban.Realtime.Features.Boards;
using Kaban.Realtime.Infrastructure.Auth;
using Kaban.Realtime.Infrastructure.Messaging;
using Kaban.Realtime.Infrastructure.Telemetry;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRealtimeAuth(builder.Configuration);
builder.Services.AddSignalR();
builder.Services.AddRealtimeMessaging(builder.Configuration);
builder.Services.AddHealthChecks();
builder.AddRealtimeTelemetry();

var app = builder.Build();

app.UseWebSockets();
app.UseAuthentication();
app.UseAuthorization();

app.MapHub<BoardHub>(BoardHub.Route, options => options.CloseOnAuthenticationExpiration = true);
app.MapHealthChecks("/health/live");
app.MapHealthChecks("/health/ready");

app.Run();
