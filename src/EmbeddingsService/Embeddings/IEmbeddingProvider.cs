namespace EmbeddingsService.Embeddings;

/// <summary>
/// Puerto de dominio que abstrae el motor de inferencia de embeddings.
/// La implementación por defecto es <c>OllamaEmbeddingProvider</c>.
/// </summary>
public interface IEmbeddingProvider
{
    /// <summary>Modelo usado cuando el llamante no especifica uno.</summary>
    string DefaultModel { get; }

    /// <summary>
    /// Genera los embeddings de un lote de textos en una sola operación (1..N).
    /// Devuelve un resultado por cada entrada, en el mismo orden.
    /// </summary>
    Task<IReadOnlyList<EmbeddingResult>> GenerateBatchAsync(
        IReadOnlyList<string> inputs, string? model, CancellationToken ct);

    /// <summary>Comprueba que el motor está accesible (para health checks).</summary>
    Task<bool> IsHealthyAsync(CancellationToken ct);
}
