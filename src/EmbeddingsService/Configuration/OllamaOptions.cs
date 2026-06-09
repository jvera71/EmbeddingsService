using System.ComponentModel.DataAnnotations;

namespace EmbeddingsService.Configuration;

/// <summary>
/// Parámetros de conexión y comportamiento del motor de inferencia Ollama.
/// </summary>
public sealed class OllamaOptions
{
    public const string SectionName = "Ollama";

    /// <summary>URL base de la API de Ollama.</summary>
    [Required]
    public string BaseUrl { get; set; } = "http://localhost:11434";

    /// <summary>Modelo de embeddings por defecto.</summary>
    [Required]
    public string Model { get; set; } = "nomic-embed-text";

    /// <summary>Timeout por petición de inferencia.</summary>
    [Range(1, 3600)]
    public int RequestTimeoutSeconds { get; set; } = 60;

    /// <summary>
    /// Capacidad de la cola de ALTA prioridad (peticiones inmediatas). Si se satura,
    /// las nuevas peticiones inmediatas se rechazan con 503.
    /// </summary>
    [Range(1, int.MaxValue)]
    public int HighPriorityQueueCapacity { get; set; } = 100;

    /// <summary>
    /// Tiempo máximo que una petición inmediata espera (en cola + inferencia) antes de
    /// devolver 504. Acota la espera cuando hay mucho trabajo de tiempo real por delante.
    /// </summary>
    [Range(1, 3600)]
    public int ImmediateMaxWaitSeconds { get; set; } = 120;

    /// <summary>Normaliza (L2) los vectores resultantes.</summary>
    public bool NormalizeVectors { get; set; } = false;
}
