using System.Diagnostics;

namespace EmbeddingsService.Diagnostics;

/// <summary>Nombres y fuentes compartidas de telemetría (trazas y métricas).</summary>
public static class Telemetry
{
    public const string ServiceName = "EmbeddingsService";
    public const string MeterName = "EmbeddingsService";

    /// <summary>Fuente de actividades (spans) propias del servicio.</summary>
    public static readonly ActivitySource ActivitySource = new(ServiceName);
}
