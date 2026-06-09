using System.Text.Json;
using EmbeddingsService.Common;
using EmbeddingsService.Configuration;
using EmbeddingsService.Data;
using EmbeddingsService.Diagnostics;
using EmbeddingsService.Domain;
using EmbeddingsService.Embeddings;
using EmbeddingsService.Scheduling;
using EmbeddingsService.Webhooks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EmbeddingsService.Jobs;

/// <summary>
/// Hosted service que consume jobs de la cola, ejecuta la inferencia en Ollama,
/// persiste el resultado y registra la notificación de webhook en el outbox.
/// </summary>
public sealed class EmbeddingWorker : BackgroundService
{
    private readonly IJobQueue _queue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOllamaScheduler _scheduler;
    private readonly EmbeddingsMetrics _metrics;
    private readonly WorkerOptions _workerOptions;
    private readonly WebhookOptions _webhookOptions;
    private readonly ILogger<EmbeddingWorker> _logger;

    public EmbeddingWorker(
        IJobQueue queue,
        IServiceScopeFactory scopeFactory,
        IOllamaScheduler scheduler,
        EmbeddingsMetrics metrics,
        IOptions<WorkerOptions> workerOptions,
        IOptions<WebhookOptions> webhookOptions,
        ILogger<EmbeddingWorker> logger)
    {
        _queue = queue;
        _scopeFactory = scopeFactory;
        _scheduler = scheduler;
        _metrics = metrics;
        _workerOptions = workerOptions.Value;
        _webhookOptions = webhookOptions.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var jobId in _queue.DequeueAllAsync(stoppingToken))
        {
            try
            {
                await ProcessAsync(jobId, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error no controlado procesando el job {JobId}", jobId);
            }
        }
    }

    private async Task ProcessAsync(string jobId, CancellationToken ct)
    {
        using var activity = Telemetry.ActivitySource.StartActivity("process_job");
        activity?.SetTag("job.id", jobId);

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == jobId, ct).ConfigureAwait(false);
        if (job is null)
        {
            _logger.LogWarning("Job {JobId} no encontrado en la base de datos", jobId);
            return;
        }

        if (job.Status is JobStatus.Completed or JobStatus.Failed)
            return; // Ya procesado (entrega duplicada en la cola).

        job.Status = JobStatus.Processing;
        job.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        var inputs = AppJson.Deserialize<string[]>(job.InputsJson) ?? Array.Empty<string>();

        try
        {
            var results = new List<EmbeddingResult>(inputs.Length);
            var batchSize = Math.Max(1, _workerOptions.MaxBackgroundBatchSize);
            foreach (var chunk in inputs.Chunk(batchSize))
            {
                // Cada chunk es una unidad de trabajo (una llamada a Ollama) con prioridad BAJA:
                // puede ser preemptido por trabajo en tiempo real (OllamaPreemptedException).
                var part = await _scheduler
                    .SubmitBatchAsync(chunk, job.Model, OllamaPriority.Background, ct)
                    .ConfigureAwait(false);
                results.AddRange(part);
            }

            job.ResultsJson = AppJson.Serialize(results);
            job.Status = JobStatus.Completed;
            job.CompletedAt = DateTimeOffset.UtcNow;
            job.UpdatedAt = job.CompletedAt.Value;
            job.ErrorCode = null;
            job.ErrorMessage = null;

            await EnqueueWebhookAsync(db, job, results, ct).ConfigureAwait(false);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            _metrics.RecordJobCompleted();
            _logger.LogInformation("Job {JobId} completado ({Count} embeddings)", jobId, results.Count);
        }
        catch (OllamaPreemptedException)
        {
            // Preempción por trabajo en tiempo real: NO es un fallo. Vuelve a Pending sin
            // incrementar RetryCount; el dispatcher lo reencola tras un pequeño retardo
            // (evita giro si hay trabajo en tiempo real continuo).
            job.Status = JobStatus.Pending;
            job.NextAttemptAt = DateTimeOffset.UtcNow.AddSeconds(
                Math.Max(0, _workerOptions.PreemptionRequeueDelaySeconds));
            job.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            _logger.LogInformation("Job {JobId} preemptido por trabajo en tiempo real; reencolado sin penalización", jobId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await HandleFailureAsync(db, job, ex, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleFailureAsync(AppDbContext db, EmbeddingJob job, Exception ex, CancellationToken ct)
    {
        job.UpdatedAt = DateTimeOffset.UtcNow;

        if (job.RetryCount < _workerOptions.MaxJobRetries)
        {
            job.RetryCount++;
            job.Status = JobStatus.Pending;

            // Reintento diferido con backoff: el dispatcher lo reencolará cuando venza
            // NextAttemptAt. No se reencola en caliente (evita busy-loop con Ollama caído).
            var delay = RetryBackoff.ForAttempt(job.RetryCount, _workerOptions.RetryBackoffSeconds);
            job.NextAttemptAt = DateTimeOffset.UtcNow.Add(delay);

            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            _logger.LogWarning(ex, "Job {JobId} falló (reintento {Retry}/{Max}); reintento en {Delay}s",
                job.Id, job.RetryCount, _workerOptions.MaxJobRetries, (int)delay.TotalSeconds);
            return;
        }

        job.Status = JobStatus.Failed;
        job.ErrorCode = "inference_failed";
        job.ErrorMessage = ex.Message;
        job.CompletedAt = DateTimeOffset.UtcNow;

        await EnqueueWebhookAsync(db, job, results: null, ct).ConfigureAwait(false);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        _metrics.RecordJobFailed();
        _logger.LogError(ex, "Job {JobId} marcado como Failed tras agotar reintentos", job.Id);
    }

    private async Task EnqueueWebhookAsync(AppDbContext db, EmbeddingJob job, List<EmbeddingResult>? results, CancellationToken ct)
    {
        if (!_webhookOptions.Enabled || string.IsNullOrWhiteSpace(job.CallbackUrl))
            return;

        var payload = new WebhookPayload
        {
            WebhookId = Guid.NewGuid().ToString("n"),
            JobId = job.Id,
            Status = job.Status.ToString(),
            Model = job.Model,
            CompletedAt = job.CompletedAt ?? DateTimeOffset.UtcNow,
            StatusUrl = $"/v1/embeddings/jobs/{job.Id}",
            Metadata = ParseMetadata(job.MetadataJson),
            Results = results?
                .Select(r => new WebhookResult(
                    r.Input,
                    r.Dimensions,
                    _webhookOptions.IncludeEmbedding ? r.Embedding : null))
                .ToArray(),
            Error = job.Status == JobStatus.Failed
                ? new WebhookError(job.ErrorCode ?? "error", job.ErrorMessage ?? "Error desconocido")
                : null
        };

        var delivery = new WebhookDelivery
        {
            Id = payload.WebhookId,
            JobId = job.Id,
            Url = job.CallbackUrl!,
            PayloadJson = AppJson.Serialize(payload),
            Status = WebhookDeliveryStatus.Pending,
            NextAttemptAt = DateTimeOffset.UtcNow
        };

        await db.WebhookDeliveries.AddAsync(delivery, ct).ConfigureAwait(false);
    }

    private static JsonElement? ParseMetadata(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }
        catch
        {
            return null;
        }
    }
}
