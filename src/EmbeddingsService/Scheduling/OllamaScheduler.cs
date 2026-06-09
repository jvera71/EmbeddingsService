using System.Diagnostics;
using System.Threading.Channels;
using EmbeddingsService.Configuration;
using EmbeddingsService.Diagnostics;
using EmbeddingsService.Embeddings;
using Microsoft.Extensions.Options;

namespace EmbeddingsService.Scheduling;

/// <summary>
/// Implementación del planificador: un único bucle consumidor que es el exclusivo invocador
/// de Ollama. Mantiene dos colas (ALTA = tiempo real, BAJA = segundo plano), vacía siempre la
/// de ALTA antes de tomar de la de BAJA y preempta la inferencia de segundo plano en curso
/// cuando entra trabajo de tiempo real.
/// </summary>
public sealed class OllamaScheduler : BackgroundService, IOllamaScheduler
{
    private sealed record WorkItem(
        IReadOnlyList<string> Inputs,
        string? Model,
        OllamaPriority Priority,
        CancellationToken CallerToken,
        TaskCompletionSource<IReadOnlyList<EmbeddingResult>> Completion);

    private readonly Channel<WorkItem> _high;
    private readonly Channel<WorkItem> _low;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly EmbeddingsMetrics _metrics;
    private readonly ILogger<OllamaScheduler> _logger;

    private readonly object _lock = new();
    private CancellationTokenSource? _currentBackgroundCts;

    /// <summary>Profundidad de la cola de ALTA prioridad (para métricas).</summary>
    public int RealtimeQueueDepth => _high.Reader.Count;

    /// <summary>Profundidad de la cola de BAJA prioridad (para métricas).</summary>
    public int BackgroundQueueDepth => _low.Reader.Count;

    public OllamaScheduler(
        IServiceScopeFactory scopeFactory,
        IOptions<OllamaOptions> options,
        EmbeddingsMetrics metrics,
        ILogger<OllamaScheduler> logger)
    {
        _scopeFactory = scopeFactory;
        _metrics = metrics;
        _logger = logger;

        var capacity = Math.Max(1, options.Value.HighPriorityQueueCapacity);
        _high = Channel.CreateBounded<WorkItem>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait, // TryWrite devuelve false cuando está llena.
            SingleReader = true,
            SingleWriter = false
        });
        _low = Channel.CreateUnbounded<WorkItem>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });
    }

    public async Task<EmbeddingResult> SubmitAsync(
        string input, string? model, OllamaPriority priority, CancellationToken ct)
    {
        var results = await SubmitBatchAsync(new[] { input }, model, priority, ct).ConfigureAwait(false);
        return results[0];
    }

    public async Task<IReadOnlyList<EmbeddingResult>> SubmitBatchAsync(
        IReadOnlyList<string> inputs, string? model, OllamaPriority priority, CancellationToken ct)
    {
        var item = new WorkItem(
            inputs, model, priority, ct,
            new TaskCompletionSource<IReadOnlyList<EmbeddingResult>>(TaskCreationOptions.RunContinuationsAsynchronously));

        if (priority == OllamaPriority.Realtime)
        {
            if (!_high.Writer.TryWrite(item))
                throw new OllamaQueueFullException();

            // Libera Ollama de inmediato cancelando cualquier trabajo de segundo plano en curso.
            SignalPreemption();
        }
        else
        {
            await _low.Writer.WriteAsync(item, ct).ConfigureAwait(false);
        }

        return await item.Completion.Task.WaitAsync(ct).ConfigureAwait(false);
    }

    private void SignalPreemption()
    {
        CancellationTokenSource? cts;
        lock (_lock) { cts = _currentBackgroundCts; }
        try { cts?.Cancel(); }
        catch (ObjectDisposedException) { /* el trabajo de fondo ya terminó */ }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Planificador de Ollama iniciado (concurrencia = 1).");

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                WorkItem item;
                try
                {
                    item = await DequeueNextAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                await RunItemAsync(item, stoppingToken).ConfigureAwait(false);
            }
        }
        finally
        {
            DrainOnShutdown();
        }
    }

    /// <summary>Obtiene el siguiente ítem dando prioridad absoluta a la cola ALTA.</summary>
    private async Task<WorkItem> DequeueNextAsync(CancellationToken ct)
    {
        while (true)
        {
            // Importante: Task.WhenAny no propaga la cancelación, así que la observamos
            // explícitamente aquí para que el bucle termine al detener el servicio
            // (de lo contrario giraría indefinidamente con el token ya cancelado).
            ct.ThrowIfCancellationRequested();

            if (_high.Reader.TryRead(out var hi))
                return hi;

            if (_low.Reader.TryRead(out var lo))
            {
                // Doble comprobación: si justo entró trabajo de ALTA, ese va primero
                // y el de BAJA vuelve a la cola (su orden relativo no es crítico).
                if (_high.Reader.TryRead(out var hi2))
                {
                    await _low.Writer.WriteAsync(lo, ct).ConfigureAwait(false);
                    return hi2;
                }
                return lo;
            }

            var highWait = _high.Reader.WaitToReadAsync(ct).AsTask();
            var lowWait = _low.Reader.WaitToReadAsync(ct).AsTask();
            await Task.WhenAny(highWait, lowWait).ConfigureAwait(false);
        }
    }

    private async Task RunItemAsync(WorkItem item, CancellationToken stoppingToken)
    {
        // El llamante ya se fue: no malgastamos a Ollama.
        if (item.CallerToken.IsCancellationRequested)
        {
            item.Completion.TrySetCanceled(item.CallerToken);
            return;
        }

        var cts = CancellationTokenSource.CreateLinkedTokenSource(item.CallerToken, stoppingToken);
        var preemptible = item.Priority == OllamaPriority.Background;
        if (preemptible)
        {
            lock (_lock) { _currentBackgroundCts = cts; }

            // Antes de enviar trabajo de fondo a Ollama, comprueba que no haya trabajo en
            // tiempo real esperando. Si lo hay, no se arranca: se preempta de inmediato.
            if (_high.Reader.Count > 0)
            {
                lock (_lock) { if (ReferenceEquals(_currentBackgroundCts, cts)) _currentBackgroundCts = null; }
                cts.Dispose();
                _metrics.RecordPreemption();
                item.Completion.TrySetException(new OllamaPreemptedException());
                return;
            }
        }

        var priorityTag = item.Priority == OllamaPriority.Realtime ? "realtime" : "background";
        var count = item.Inputs.Count;
        using var activity = Telemetry.ActivitySource.StartActivity("ollama.inference");
        activity?.SetTag("priority", priorityTag);
        activity?.SetTag("batch.size", count);
        var stopwatch = Stopwatch.StartNew();

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var provider = scope.ServiceProvider.GetRequiredService<IEmbeddingProvider>();

            var results = await provider.GenerateBatchAsync(item.Inputs, item.Model, cts.Token).ConfigureAwait(false);
            _metrics.RecordInference(priorityTag, "ok", stopwatch.Elapsed.TotalSeconds, count);
            item.Completion.TrySetResult(results);
        }
        catch (OperationCanceledException)
        {
            // Distingue preempción (cancela el CTS de fondo, pero no el del llamante ni el de parada)
            // de una cancelación legítima del llamante o del apagado del servicio.
            if (preemptible
                && !item.CallerToken.IsCancellationRequested
                && !stoppingToken.IsCancellationRequested)
            {
                _metrics.RecordPreemption();
                _metrics.RecordInference(priorityTag, "preempted", stopwatch.Elapsed.TotalSeconds, count);
                activity?.SetStatus(ActivityStatusCode.Error, "preempted");
                item.Completion.TrySetException(new OllamaPreemptedException());
            }
            else
            {
                item.Completion.TrySetCanceled();
            }
        }
        catch (Exception ex)
        {
            _metrics.RecordInference(priorityTag, "error", stopwatch.Elapsed.TotalSeconds, count);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            item.Completion.TrySetException(ex);
        }
        finally
        {
            if (preemptible)
                lock (_lock) { if (ReferenceEquals(_currentBackgroundCts, cts)) _currentBackgroundCts = null; }
            cts.Dispose();
        }
    }

    private void DrainOnShutdown()
    {
        while (_high.Reader.TryRead(out var it))
            it.Completion.TrySetCanceled();
        while (_low.Reader.TryRead(out var it))
            it.Completion.TrySetCanceled();
    }
}
