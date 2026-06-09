using EmbeddingsService.Embeddings;

namespace EmbeddingsService.Scheduling;

/// <summary>
/// Punto único de acceso a Ollama. Serializa todas las inferencias (concurrencia global = 1),
/// da prioridad absoluta al trabajo en tiempo real y preempta el trabajo de segundo plano
/// cuando llega una petición inmediata. Es el ÚNICO componente que invoca a
/// <see cref="IEmbeddingProvider"/>.
/// </summary>
public interface IOllamaScheduler
{
    /// <summary>
    /// Envía un texto a generar y espera el resultado respetando la prioridad indicada.
    /// </summary>
    /// <exception cref="OllamaQueueFullException">La cola de alta prioridad está llena.</exception>
    /// <exception cref="OllamaPreemptedException">El trabajo (Background) fue preemptido.</exception>
    /// <exception cref="OperationCanceledException">El llamante canceló la espera.</exception>
    Task<EmbeddingResult> SubmitAsync(string input, string? model, OllamaPriority priority, CancellationToken ct);

    /// <summary>
    /// Envía un lote de textos como una única unidad de trabajo (una sola llamada a Ollama,
    /// preemptible como bloque) y espera todos los resultados.
    /// </summary>
    /// <exception cref="OllamaQueueFullException">La cola de alta prioridad está llena.</exception>
    /// <exception cref="OllamaPreemptedException">El trabajo (Background) fue preemptido.</exception>
    /// <exception cref="OperationCanceledException">El llamante canceló la espera.</exception>
    Task<IReadOnlyList<EmbeddingResult>> SubmitBatchAsync(
        IReadOnlyList<string> inputs, string? model, OllamaPriority priority, CancellationToken ct);
}
