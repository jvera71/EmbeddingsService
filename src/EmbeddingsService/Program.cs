using EmbeddingsService.Api;
using EmbeddingsService.Auth;
using EmbeddingsService.Common;
using EmbeddingsService.Configuration;
using EmbeddingsService.Data;
using EmbeddingsService.Diagnostics;
using EmbeddingsService.Embeddings;
using EmbeddingsService.Health;
using EmbeddingsService.Jobs;
using EmbeddingsService.Scheduling;
using EmbeddingsService.Webhooks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Scalar.AspNetCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// Ejecutar como servicio de Windows (no-op cuando se arranca como consola).
builder.Host.UseWindowsService();

// ----- Logging estructurado (Serilog: consola + archivo rotado) -----
builder.Host.UseSerilog((context, config) => config
    .ReadFrom.Configuration(context.Configuration)
    .Enrich.FromLogContext()
    .Enrich.With(new TraceIdEnricher())
    .Enrich.WithProperty("service", Telemetry.ServiceName)
    .WriteTo.Console()
    .WriteTo.File(
        Path.Combine(AppContext.BaseDirectory, "logs", "embeddings-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 14));

// ----- Configuración tipada (validada por DataAnnotations + reglas de coherencia al arrancar) -----
builder.Services.AddOptions<OllamaOptions>()
    .Bind(builder.Configuration.GetSection(OllamaOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<WorkerOptions>()
    .Bind(builder.Configuration.GetSection(WorkerOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<WebhookOptions>()
    .Bind(builder.Configuration.GetSection(WebhookOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<LimitsOptions>()
    .Bind(builder.Configuration.GetSection(LimitsOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<AuthOptions>()
    .Bind(builder.Configuration.GetSection(AuthOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<RetentionOptions>()
    .Bind(builder.Configuration.GetSection(RetentionOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();

builder.Services.AddSingleton<IValidateOptions<OllamaOptions>, OllamaOptionsValidator>();
builder.Services.AddSingleton<IValidateOptions<WebhookOptions>, WebhookOptionsValidator>();
builder.Services.AddSingleton<IValidateOptions<AuthOptions>, AuthOptionsValidator>();
builder.Services.AddSingleton<IValidateOptions<RetentionOptions>, RetentionOptionsValidator>();

var ollamaOptions = builder.Configuration.GetSection(OllamaOptions.SectionName).Get<OllamaOptions>() ?? new OllamaOptions();
var workerOptions = builder.Configuration.GetSection(WorkerOptions.SectionName).Get<WorkerOptions>() ?? new WorkerOptions();
var webhookOptions = builder.Configuration.GetSection(WebhookOptions.SectionName).Get<WebhookOptions>() ?? new WebhookOptions();

// ----- Autenticación por API key (opt-in; ver Auth en appsettings) -----
builder.Services.AddAuthentication(ApiKeyDefaults.Scheme)
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(ApiKeyDefaults.Scheme, null);
builder.Services.AddAuthorization();

// ----- Observabilidad: métricas (Prometheus en /metrics) y trazas (OTLP opcional) -----
builder.Services.AddSingleton<EmbeddingsMetrics>();
builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService(Telemetry.ServiceName))
    .WithMetrics(m => m
        .AddMeter(Telemetry.MeterName)
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation()
        .AddPrometheusExporter())
    .WithTracing(t => t
        .AddSource(Telemetry.ServiceName)
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation());
// Para exportar trazas a un colector: añadir el paquete
// OpenTelemetry.Exporter.OpenTelemetryProtocol y `.AddOtlpExporter(...)` con OpenTelemetry:OtlpEndpoint.

// ----- Serialización JSON de la API alineada con AppJson -----
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = AppJson.Options.PropertyNamingPolicy;
    o.SerializerOptions.DefaultIgnoreCondition = AppJson.Options.DefaultIgnoreCondition;
    foreach (var converter in AppJson.Options.Converters)
        o.SerializerOptions.Converters.Add(converter);
});

// ----- Persistencia (EF Core + SQLite) -----
var connectionString = builder.Configuration.GetConnectionString("Database") ?? "Data Source=embeddings.db";
builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite(connectionString));

// ----- Motor de embeddings (Ollama) -----
builder.Services.AddHttpClient<IEmbeddingProvider, OllamaEmbeddingProvider>(c =>
    {
        c.BaseAddress = new Uri(ollamaOptions.BaseUrl);
        c.Timeout = Timeout.InfiniteTimeSpan; // El timeout lo gestiona el handler de resiliencia.
    })
    .AddStandardResilienceHandler(o =>
    {
        var attempt = TimeSpan.FromSeconds(Math.Max(1, ollamaOptions.RequestTimeoutSeconds));
        o.AttemptTimeout.Timeout = attempt;
        o.TotalRequestTimeout.Timeout = attempt * 3;
        o.CircuitBreaker.SamplingDuration = attempt * 2;
        o.Retry.MaxRetryAttempts = 2;
    });

// ----- Planificador de Ollama (concurrencia = 1, prioridades y preempción) -----
builder.Services.AddSingleton<OllamaScheduler>();
builder.Services.AddSingleton<IOllamaScheduler>(sp => sp.GetRequiredService<OllamaScheduler>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<OllamaScheduler>());

// ----- Cola en proceso (jobs de segundo plano) -----
builder.Services.AddSingleton<ChannelJobQueue>();
builder.Services.AddSingleton<IJobQueue>(sp => sp.GetRequiredService<ChannelJobQueue>());

// ----- Workers de procesamiento diferido -----
builder.Services.AddHostedService<StartupRecoveryService>();
builder.Services.AddHostedService<JobDispatcher>();
builder.Services.AddHostedService<RetentionService>();
for (var i = 0; i < Math.Max(1, workerOptions.WorkerCount); i++)
    builder.Services.AddSingleton<IHostedService>(sp => ActivatorUtilities.CreateInstance<EmbeddingWorker>(sp));

// ----- Despachador de webhooks -----
builder.Services.AddHttpClient(WebhookDispatcher.HttpClientName, c =>
    c.Timeout = TimeSpan.FromSeconds(Math.Max(1, webhookOptions.RequestTimeoutSeconds)));
builder.Services.AddHostedService<WebhookDispatcher>();

// ----- OpenAPI (documento nativo .NET 9 + esquema de seguridad API key) -----
builder.Services.AddOpenApi(options =>
    options.AddDocumentTransformer<ApiKeySecuritySchemeTransformer>());

// ----- Health checks -----
builder.Services.AddHealthChecks()
    .AddCheck<OllamaHealthCheck>("ollama", tags: new[] { "ready" })
    .AddDbContextCheck<AppDbContext>("database", tags: new[] { "ready" });

var app = builder.Build();

// Conecta las profundidades de cola a las métricas observables.
var metrics = app.Services.GetRequiredService<EmbeddingsMetrics>();
var schedulerInstance = app.Services.GetRequiredService<OllamaScheduler>();
var jobQueueInstance = app.Services.GetRequiredService<ChannelJobQueue>();
metrics.SetQueueDepthProviders(
    () => schedulerInstance.RealtimeQueueDepth,
    () => schedulerInstance.BackgroundQueueDepth,
    () => jobQueueInstance.Count);

app.UseSerilogRequestLogging();

app.UseAuthentication();
app.UseAuthorization();

// Endpoint de métricas Prometheus (público).
app.MapPrometheusScrapingEndpoint(); // /metrics

// Documento OpenAPI (/openapi/v1.json) + UI Scalar (/scalar) sólo fuera de producción.
app.MapOpenApi();
if (!app.Environment.IsProduction())
    app.MapScalarApiReference();

app.MapEmbeddingsApi();

// Liveness: el proceso responde (sin dependencias).
app.MapHealthChecks("/health", new() { Predicate = _ => false });
// Readiness: incluye disponibilidad de Ollama.
app.MapHealthChecks("/health/ready", new()
{
    Predicate = check => check.Tags.Contains("ready")
});

app.Run();

/// <summary>Punto de entrada expuesto como parcial público para tests de integración (WebApplicationFactory).</summary>
public partial class Program { }
