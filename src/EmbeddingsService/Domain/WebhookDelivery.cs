namespace EmbeddingsService.Domain;

/// <summary>
/// Entrada del outbox de webhooks: intención persistida de notificar a un cliente.
/// </summary>
public sealed class WebhookDelivery
{
    public string Id { get; set; } = Guid.NewGuid().ToString("n");

    public string JobId { get; set; } = string.Empty;

    public string Url { get; set; } = string.Empty;

    /// <summary>Cuerpo JSON ya construido que se enviará al cliente.</summary>
    public string PayloadJson { get; set; } = "{}";

    public WebhookDeliveryStatus Status { get; set; } = WebhookDeliveryStatus.Pending;

    public int Attempts { get; set; }

    public DateTimeOffset NextAttemptAt { get; set; } = DateTimeOffset.UtcNow;

    public int? LastResponseCode { get; set; }

    public string? LastError { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
