namespace EmbeddingsService.Scheduling;

/// <summary>Se lanza cuando la cola de alta prioridad está saturada y no admite más trabajo inmediato.</summary>
public sealed class OllamaQueueFullException : Exception
{
    public OllamaQueueFullException()
        : base("La cola de alta prioridad está saturada.") { }
}

/// <summary>
/// Se lanza cuando una inferencia de segundo plano es cancelada (preemptida) porque
/// llegó trabajo en tiempo real. No es un fallo: el job debe reencolarse sin penalización.
/// </summary>
public sealed class OllamaPreemptedException : Exception
{
    public OllamaPreemptedException()
        : base("La inferencia de segundo plano fue preemptida por trabajo en tiempo real.") { }
}
