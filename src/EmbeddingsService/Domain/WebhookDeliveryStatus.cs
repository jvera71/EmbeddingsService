namespace EmbeddingsService.Domain;

/// <summary>Estados de una entrega de webhook en el outbox.</summary>
public enum WebhookDeliveryStatus
{
    Pending = 0,
    Delivered = 1,
    Failed = 2,
    Undeliverable = 3
}
