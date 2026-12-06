using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using SmartLost.BuildingBlocks.AspNetCore;
using SmartLost.BuildingBlocks.AspNetCore.Diagnostics;
using SmartLost.MatchingService.Api.Diagnostics;
using SmartLost.MatchingService.Application;
using SmartLost.MatchingService.Application.Interfaces;
using SmartLost.MatchingService.Application.Profiling;
using SmartLost.MatchingService.Application.Services;
using SmartLost.MatchingService.Domain.ValueObjects;
using SmartLost.MatchingService.Infrastructure;
using SmartLost.MatchingService.Infrastructure.Persistence;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers()
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddOpenApi();
builder.Services.AddBuildingBlocksApi();
builder.Services.AddSmartLostMetrics(builder.Configuration, "matching");

MatchingProfilingOptions profiling = builder.Configuration.GetSection("Matching:Profiling").Get<MatchingProfilingOptions>()
    ?? new MatchingProfilingOptions();
var matching = new MatchingOptions
{
    VisualLabelMaximumBonus = builder.Configuration.GetValue("Matching:VisualLabelMaximumBonus", 0.02d),
    UseTextFirstSuggestions = builder.Configuration.GetValue("Matching:UseTextFirstSuggestions", true),
    TextSimilarityWeight = builder.Configuration.GetValue("Matching:TextSimilarityWeight", 0.35d)
};
if (!string.IsNullOrWhiteSpace(builder.Configuration["AiRuntime:BaseUrl"]))
{
    EmbeddingVersion dino = MatchingOptions.Dinov3Version;
    matching = matching with
    {
        EmbeddingVersion = MatchingOptions.FromRuntime(dino.ModelVersion, dino.PreprocessingVersion)
    };
    profiling = profiling with
    {
        AiCallTimeout = builder.Configuration.GetValue("AiRuntime:CallTimeout", TimeSpan.FromMinutes(2))
    };
}
builder.Services.AddApplication(matchingOptions: matching, profilingOptions: profiling);
builder.Services.AddInfrastructure(builder.Configuration);
// Must follow AddInfrastructure, which registers the selected AI adapters being decorated.
builder.Services.AddMatchingAiProfiling();

// Recent logs back the development-only GET /api/matching/demo/logs endpoint.
builder.Services.AddSingleton<RecentLogBuffer>();
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddSingleton<ILoggerProvider, RecentLogProvider>();
}

WebApplication app = builder.Build();
// Resolving the adapter validates the shared inference HTTP configuration before accepting work.
using (IServiceScope inferenceScope = app.Services.CreateScope())
{
    _ = inferenceScope.ServiceProvider.GetRequiredService<IImageEmbeddingGenerator>();
}
app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("../openapi/v1.json", "SmartLost MatchingService v1");
        options.DocumentTitle = "SmartLost MatchingService API";
    });
}
else
{
    app.UseHttpsRedirection();
}

app.MapControllers();
// Liveness runs no checks, so a database outage never restarts the process.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
// Readiness only reads connectivity and EF migration history.
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains(MatchingDatabaseHealthCheck.ReadinessTag)
});

app.Run();
