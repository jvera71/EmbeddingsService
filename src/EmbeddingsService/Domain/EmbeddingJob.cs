namespace EmbeddingsService.Domain;

/// <summary>
/// Registro persistente de una solicitud de generación de embeddings en segundo plano.
/// </summary>
public sealed class EmbeddingJob
{
    public string Id { get; set; } = Guid.NewGuid().ToString("n");

    public JobStatus Status { get; set; } = JobStatus.Pending;

    public string Model { get; set; } = string.Empty;

    /// <summary>Lista de textos de entrada, serializada como JSON (string[]).</summary>
    public string InputsJson { get; set; } = "[]";

    /// <summary>Vectores resultantes, serializados como JSON. Null hasta completar.</summary>
    public string? ResultsJson { get; set; }

    /// <summary>URL de callback para la notificación por webhook (opcional).</summary>
    public string? CallbackUrl { get; set; }

    /// <summary>Metadatos de eco proporcionados por el cliente (JSON, opcional).</summary>
    public string? MetadataJson { get; set; }

    public string? ErrorCode { get; set; }

    public string? ErrorMessage { get; set; }

    public int RetryCount { get; set; }

    /// <summary>Clave de idempotencia opcional para deduplicar solicitudes.</summary>
    public string? IdempotencyKey { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>
    /// Momento a partir del cual el job (en estado <see cref="JobStatus.Pending"/>) es elegible
    /// para ser despachado a la cola. Permite reintentos diferidos con backoff y actúa como
    /// "visibility timeout" (claim) cuando el dispatcher lo encola.
    /// </summary>
    public DateTimeOffset NextAttemptAt { get; set; } = DateTimeOffset.UtcNow;
}
