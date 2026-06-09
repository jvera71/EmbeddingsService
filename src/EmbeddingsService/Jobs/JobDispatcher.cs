using EmbeddingsService.Configuration;
using EmbeddingsService.Data;
using EmbeddingsService.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EmbeddingsService.Jobs;

/// <summary>
/// Única fuente de encolado de jobs de segundo plano. Sondea periódicamente la base de datos
/// en busca de jobs <see cref="JobStatus.Pending"/> ya elegibles (<c>NextAttemptAt &lt;= ahora</c>)
/// y los encola. Al despachar, aplica un "visibility timeout" (adelanta <c>NextAttemptAt</c>) que
/// actúa como claim: evita doble despacho mientras el worker lo procesa y permite recuperar jobs
/// si el worker cae. Reintentos y preempciones se reflejan ajustando <c>NextAttemptAt</c>, por lo
/// que el reencolado es siempre diferido (sin busy-loop).
/// </summary>
public sealed class JobDispatcher : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IJobQueue _queue;
    private readonly WorkerOptions _options;
    private readonly ILogger<JobDispatcher> _logger;

    public JobDispatcher(
        IServiceScopeFactory scopeFactory,
        IJobQueue queue,
        IOptions<WorkerOptions> options,
        ILogger<JobDispatcher> logger)
    {
        _scopeFactory = scopeFactory;
        _queue = queue;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(1, _options.DispatchPollIntervalSeconds));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await DispatchDueAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error en el ciclo del dispatcher de jobs");
            }

            try { await Task.Delay(interval, stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    internal async Task DispatchDueAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var now = DateTimeOffset.UtcNow;
        var due = await db.Jobs
            .Where(j => j.Status == JobStatus.Pending && j.NextAttemptAt <= now)
            .OrderBy(j => j.NextAttemptAt)
            .Take(Math.Max(1, _options.QueueCapacity))
            .ToListAsync(ct).ConfigureAwait(false);

        if (due.Count == 0)
            return;

        var visibility = TimeSpan.FromSeconds(Math.Max(1, _options.VisibilityTimeoutSeconds));
        var dispatched = 0;

        foreach (var job in due)
        {
            // Encola primero; sólo si entra en la cola se "reclama" (claim) el job.
            if (!await _queue.TryEnqueueAsync(job.Id, ct).ConfigureAwait(false))
                break; // Cola llena: el resto se intentará en el próximo ciclo.

            job.NextAttemptAt = DateTimeOffset.UtcNow.Add(visibility);
            job.UpdatedAt = DateTimeOffset.UtcNow;
            dispatched++;
        }

        if (dispatched > 0)
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            _logger.LogDebug("Dispatcher: {Count} jobs despachados.", dispatched);
        }
    }
}
