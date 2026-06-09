namespace EmbeddingsService.Domain;

/// <summary>Estados del ciclo de vida de una solicitud de embedding diferida.</summary>
public enum JobStatus
{
    Pending = 0,
    Processing = 1,
    Completed = 2,
    Failed = 3
}
