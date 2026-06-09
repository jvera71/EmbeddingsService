using System.Diagnostics.Metrics;

namespace EmbeddingsService.Diagnostics;

/// <summary>
/// Instrumentos de métricas del servicio (System.Diagnostics.Metrics). Se exponen en /metrics
/// vía el exportador Prometheus de OpenTelemetry. Registrado como singleton.
/// </summary>
public sealed class EmbeddingsMetrics : IDisposable
{
    private readonly Meter _meter;

    private readonly Counter<long> _inferences;
    private readonly Histogram<double> _inferenceDuration;
    private readonly Counter<long> _preemptions;
    private readonly Counter<long> _jobsCompleted;
    private readonly Counter<long> _jobsFailed;
    private readonly Counter<long> _webhookAttempts;
    private readonly Counter<long> _webhookDelivered;

    // Proveedores de profundidad de cola (se fijan en el arranque para evitar ciclos de DI).
    private volatile Func<int> _highDepth = () => 0;
    private volatile Func<int> _lowDepth = () => 0;
    private volatile Func<int> _jobsQueueDepth = () => 0;

    public EmbeddingsMetrics()
    {
        _meter = new Meter(Telemetry.MeterName);

        _inferences = _meter.CreateCounter<long>(
            "embeddings.inferences", unit: "{inference}",
            description: "Inferencias realizadas, por prioridad y resultado (ok/error/preempted).");
        _inferenceDuration = _meter.CreateHistogram<double>(
            "embeddings.inference.duration", unit: "s",
            description: "Duración de las inferencias contra Ollama.");
        _preemptions = _meter.CreateCounter<long>(
            "embeddings.preemptions", unit: "{preemption}",
            description: "Veces que un trabajo de segundo plano fue preemptido por tiempo real.");
        _jobsCompleted = _meter.CreateCounter<long>(
            "embeddings.jobs.completed", unit: "{job}", description: "Jobs completados.");
        _jobsFailed = _meter.CreateCounter<long>(
            "embeddings.jobs.failed", unit: "{job}", description: "Jobs fallidos (reintentos agotados).");
        _webhookAttempts = _meter.CreateCounter<long>(
            "embeddings.webhooks.attempts", unit: "{attempt}", description: "Intentos de entrega de webhook.");
        _webhookDelivered = _meter.CreateCounter<long>(
            "embeddings.webhooks.delivered", unit: "{delivery}", description: "Webhooks entregados con éxito.");

        _meter.CreateObservableGauge("embeddings.queue.realtime.depth",
            () => _highDepth(), unit: "{item}", description: "Profundidad de la cola de ALTA prioridad.");
        _meter.CreateObservableGauge("embeddings.queue.background.depth",
            () => _lowDepth(), unit: "{item}", description: "Profundidad de la cola de BAJA prioridad.");
        _meter.CreateObservableGauge("embeddings.queue.jobs.depth",
            () => _jobsQueueDepth(), unit: "{item}", description: "Jobs en la cola de despacho en memoria.");
    }

    public void SetQueueDepthProviders(Func<int> realtime, Func<int> background, Func<int> jobs)
    {
        _highDepth = realtime;
        _lowDepth = background;
        _jobsQueueDepth = jobs;
    }

    public void RecordInference(string priority, string outcome, double seconds, int count = 1)
    {
        _inferences.Add(count,
            new KeyValuePair<string, object?>("priority", priority),
            new KeyValuePair<string, object?>("outcome", outcome));
        _inferenceDuration.Record(seconds, new KeyValuePair<string, object?>("priority", priority));
    }

    public void RecordPreemption() => _preemptions.Add(1);
    public void RecordJobCompleted() => _jobsCompleted.Add(1);
    public void RecordJobFailed() => _jobsFailed.Add(1);
    public void RecordWebhookAttempt() => _webhookAttempts.Add(1);
    public void RecordWebhookDelivered() => _webhookDelivered.Add(1);

    public void Dispose() => _meter.Dispose();
}
