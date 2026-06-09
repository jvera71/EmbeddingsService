namespace EmbeddingsService.Scheduling;

/// <summary>Prioridad de una unidad de trabajo enviada al planificador de Ollama.</summary>
public enum OllamaPriority
{
    /// <summary>Trabajo en segundo plano. Preemptible por trabajo de alta prioridad.</summary>
    Background = 0,

    /// <summary>Trabajo en tiempo real (peticiones inmediatas). No preemptible; tiene prioridad absoluta.</summary>
    Realtime = 1
}
