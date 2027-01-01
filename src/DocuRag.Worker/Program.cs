using Azure.Monitor.OpenTelemetry.Exporter;
using DocuRag.Infrastructure.DependencyInjection;
using DocuRag.Infrastructure.OpenAI;
using DocuRag.Infrastructure.Options;
using DocuRag.Worker;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

var builder = Host.CreateApplicationBuilder(args);

// Service Bus (client + nom de queue) et toute la chaîne de traitement d'un document.
builder.Services.AddServiceBusQueue(builder.Configuration);
builder.Services.AddDocumentProcessing(builder.Configuration);
builder.Services.AddHostedService<Worker>();

// Change feed processor (J13) : statistiques d'indexation mises à jour en continu.
// Désactivable (Cosmos:ChangeFeedEnabled=false) pour l'émulateur de la stack locale.
if (builder.Configuration.GetSection(CosmosOptions.SectionName)
        .GetValue(nameof(CosmosOptions.ChangeFeedEnabled), true))
{
    builder.Services.AddHostedService<StatsChangeFeedService>();
}

// Observabilité (J12) : traces + métriques exportées vers Application Insights.
if (!string.IsNullOrEmpty(
        Environment.GetEnvironmentVariable("APPLICATIONINSIGHTS_CONNECTION_STRING")))
{
    builder.Services.AddOpenTelemetry()
        .WithTracing(tracing => tracing
            .AddSource("DocuRag.Worker")
            .AddHttpClientInstrumentation())
        .WithMetrics(metrics => metrics
            .AddMeter("DocuRag.Worker")
            .AddMeter(OpenAITokenMetrics.MeterName))
        .UseAzureMonitorExporter();
}

var host = builder.Build();
host.Run();
