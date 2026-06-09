namespace EmbeddingsService.Configuration;

/// <summary>
/// Parámetros de entrega de notificaciones por webhook (patrón outbox).
/// </summary>
public sealed class WebhookOptions
{
    public const string SectionName = "Webhooks";

    /// <summary>Habilita el despachador de webhooks.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Número máximo de intentos de entrega antes de marcar Undeliverable.</summary>
    public int MaxRetries { get; set; } = 5;

    /// <summary>Permite URLs http (no https). Desactivado por defecto por seguridad.</summary>
    public bool AllowInsecureHttp { get; set; } = false;

    /// <summary>Secreto compartido para firmar el cuerpo con HMAC-SHA256.</summary>
    public string SigningSecret { get; set; } = string.Empty;

    /// <summary>Incluir el vector en el payload del webhook (si no, sólo statusUrl).</summary>
    public bool IncludeEmbedding { get; set; } = false;

    /// <summary>Timeout por intento de entrega.</summary>
    public int RequestTimeoutSeconds { get; set; } = 15;

    /// <summary>Intervalo de sondeo del outbox en segundos.</summary>
    public int PollIntervalSeconds { get; set; } = 5;

    /// <summary>Lista blanca de hosts permitidos como destino (vacío = cualquiera). Mitiga SSRF.</summary>
    public List<string> AllowedHosts { get; set; } = new();

    /// <summary>Backoff en segundos por número de intento (índice = intento - 1).</summary>
    public int[] BackoffSeconds { get; set; } = { 10, 60, 300, 1800, 7200 };
}
