using Kaban.Realtime;

// Realtime currently exposes health endpoints only; SignalR and RabbitMQ are future work.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHealthChecks();
builder.AddRealtimeLogging();
builder.AddRealtimeTelemetry();

var app = builder.Build();
app.MapHealthChecks("/health/live");
app.MapHealthChecks("/health/ready");
app.Run();
