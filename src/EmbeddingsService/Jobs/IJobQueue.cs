namespace EmbeddingsService.Jobs;

/// <summary>
/// Cola productor/consumidor de identificadores de job entre la API y los workers.
/// </summary>
public interface IJobQueue
{
    /// <summary>Encola un job. Devuelve false si la cola está llena (backpressure).</summary>
    ValueTask<bool> TryEnqueueAsync(string jobId, CancellationToken ct);

    /// <summary>Stream asíncrono de ids de job para consumir.</summary>
    IAsyncEnumerable<string> DequeueAllAsync(CancellationToken ct);
}
