using Kaban.Api;
using Kaban.Api.Common;
using Kaban.Api.Common.Observability;

var builder = WebApplication.CreateBuilder(args);
builder.AddApiLogging();
builder.AddApiTelemetry();
builder.Services.AddApiControllersAndSwagger();
builder.Services.AddApiExceptionHandling();
builder.Services.AddApiAuthentication(builder.Configuration);
builder.Services.AddApiRateLimiter();
builder.Services.AddHealthChecks();
builder.Services.AddApplication();
builder.Services.AddApiMessaging(builder.Configuration);

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<HttpRequestLoggingMiddleware>();
app.UseExceptionHandler();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.MapControllers();
app.MapHealthChecks("/health/live");
app.MapHealthChecks("/health/ready");

app.Run();
