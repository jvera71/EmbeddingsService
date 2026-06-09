using System.ComponentModel.DataAnnotations;

namespace EmbeddingsService.Configuration;

/// <summary>
/// Política de retención/purga del almacén. Dos niveles: se vacía el vector (payload) antes
/// y se borra el job completo después; las entregas de webhook terminales también se purgan.
/// </summary>
public sealed class RetentionOptions
{
    public const string SectionName = "Retention";

    /// <summary>Habilita el barrido periódico de retención.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Intervalo entre barridos.</summary>
    [Range(1, 1440)]
    public int SweepIntervalMinutes { get; set; } = 60;

    /// <summary>Horas tras completar antes de vaciar el vector (manteniendo el estado).</summary>
    [Range(1, 100000)]
    public int ResultPayloadTtlHours { get; set; } = 24;

    /// <summary>Horas tras finalizar (Completed/Failed) antes de borrar el job completo.</summary>
    [Range(1, 100000)]
    public int JobTtlHours { get; set; } = 168;

    /// <summary>Horas antes de purgar entregas de webhook terminales (Delivered/Undeliverable).</summary>
    [Range(1, 100000)]
    public int WebhookTtlHours { get; set; } = 168;
}
