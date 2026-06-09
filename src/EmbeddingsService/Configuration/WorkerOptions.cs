using System.ComponentModel.DataAnnotations;

namespace EmbeddingsService.Configuration;

/// <summary>
/// Parámetros de la cola de trabajo, los workers y el despacho/reintento diferido.
/// </summary>
public sealed class WorkerOptions
{
    public const string SectionName = "Worker";

    /// <summary>Número de workers concurrentes que consumen la cola.</summary>
    [Range(1, 1000)]
    public int WorkerCount { get; set; } = 2;

    /// <summary>Capacidad máxima de la cola en memoria (jobs en vuelo despachados).</summary>
    [Range(1, int.MaxValue)]
    public int QueueCapacity { get; set; } = 1000;

    /// <summary>Reintentos de inferencia antes de marcar el job como Failed.</summary>
    [Range(0, 100)]
    public int MaxJobRetries { get; set; } = 3;

    /// <summary>Intervalo de sondeo del dispatcher para despachar jobs elegibles.</summary>
    [Range(1, 3600)]
    public int DispatchPollIntervalSeconds { get; set; } = 1;

    /// <summary>
    /// "Visibility timeout": tras despachar un job, no se vuelve a despachar hasta pasado
    /// este tiempo (salvo que el worker ya lo haya tomado). Protege ante caída del worker.
    /// </summary>
    [Range(1, 86400)]
    public int VisibilityTimeoutSeconds { get; set; } = 60;

    /// <summary>Backoff (segundos) entre reintentos de inferencia. Índice = nº de reintento - 1.</summary>
    public int[] RetryBackoffSeconds { get; set; } = { 10, 30, 120 };

    /// <summary>Retardo al reencolar un job preemptido (evita giro cuando hay trabajo en tiempo real continuo).</summary>
    [Range(0, 3600)]
    public int PreemptionRequeueDelaySeconds { get; set; } = 1;

    /// <summary>
    /// Tamaño máximo de lote enviado a Ollama por unidad de trabajo de fondo. Acota la latencia
    /// de preempción (un lote no es preemptible a mitad): lotes mayores se trocean.
    /// </summary>
    [Range(1, 1000)]
    public int MaxBackgroundBatchSize { get; set; } = 16;
}
