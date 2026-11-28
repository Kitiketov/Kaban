using Kaban.Worker;

// Worker hosts RabbitMQ consumers and owns business data access.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHealthChecks();
builder.AddWorkerLogging();
builder.AddWorkerTelemetry();
builder.Services.AddWorkerFeatureServices();
builder.Services.AddWorkerDatabase(builder.Configuration);
builder.Services.AddWorkerMessaging();

var app = builder.Build();
app.MapHealthChecks("/health/live");
app.MapHealthChecks("/health/ready");
app.Run();
