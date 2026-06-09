using System.ComponentModel.DataAnnotations;

namespace EmbeddingsService.Configuration;

/// <summary>Límites de validación de las entradas aceptadas por la API.</summary>
public sealed class LimitsOptions
{
    public const string SectionName = "Limits";

    /// <summary>Longitud máxima (en caracteres) de un texto de entrada.</summary>
    [Range(1, int.MaxValue)]
    public int MaxInputLength { get; set; } = 8192;

    /// <summary>Número máximo de textos por petición de job (tamaño de lote).</summary>
    [Range(1, 100000)]
    public int MaxBatchSize { get; set; } = 64;

    /// <summary>Número máximo de IDs admitidos en una consulta de estado por lote.</summary>
    [Range(1, 1000)]
    public int MaxStatusQueryIds { get; set; } = 100;
}
