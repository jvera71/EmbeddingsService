using EmbeddingsService.Configuration;
using EmbeddingsService.Data;
using EmbeddingsService.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EmbeddingsService.Jobs;

/// <summary>
/// Hosted service que aplica la política de retención: vacía el vector de jobs completados
/// antiguos (conservando su estado), borra los jobs terminales más antiguos que el TTL y
/// purga las entregas de webhook ya terminales. Usa operaciones masivas (ExecuteUpdate/Delete).
/// </summary>
public sealed class RetentionService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly RetentionOptions _options;
    private readonly ILogger<RetentionService> _logger;

    public RetentionService(
        IServiceScopeFactory scopeFactory,
        IOptions<RetentionOptions> options,
        ILogger<RetentionService> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Servicio de retención deshabilitado por configuración.");
            return;
        }

        var interval = TimeSpan.FromMinutes(Math.Max(1, _options.SweepIntervalMinutes));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SweepAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error en el barrido de retención");
            }

            try { await Task.Delay(interval, stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    internal async Task SweepAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var now = DateTimeOffset.UtcNow;
        var payloadThreshold = now.AddHours(-_options.ResultPayloadTtlHours);
        var jobThreshold = now.AddHours(-_options.JobTtlHours);
        var webhookThreshold = now.AddHours(-_options.WebhookTtlHours);

        // 1) Borra jobs terminales más antiguos que el TTL de job.
        var deletedJobs = await db.Jobs
            .Where(j => (j.Status == JobStatus.Completed || j.Status == JobStatus.Failed)
                        && j.CompletedAt != null && j.CompletedAt <= jobThreshold)
            .ExecuteDeleteAsync(ct).ConfigureAwait(false);

        // 2) Vacía el vector de jobs completados más antiguos que el TTL de payload (conserva estado).
        var clearedPayloads = await db.Jobs
            .Where(j => j.Status == JobStatus.Completed && j.ResultsJson != null
                        && j.CompletedAt != null && j.CompletedAt <= payloadThreshold)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.ResultsJson, (string?)null), ct)
            .ConfigureAwait(false);

        // 3) Purga entregas de webhook terminales más antiguas que su TTL.
        var deletedWebhooks = await db.WebhookDeliveries
            .Where(w => (w.Status == WebhookDeliveryStatus.Delivered || w.Status == WebhookDeliveryStatus.Undeliverable)
                        && w.UpdatedAt <= webhookThreshold)
            .ExecuteDeleteAsync(ct).ConfigureAwait(false);

        if (deletedJobs + clearedPayloads + deletedWebhooks > 0)
            _logger.LogInformation(
                "Retención: {DeletedJobs} jobs borrados, {ClearedPayloads} vectores vaciados, {DeletedWebhooks} webhooks purgados.",
                deletedJobs, clearedPayloads, deletedWebhooks);
    }
}
