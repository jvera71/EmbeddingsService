using System.Text.Json;
using EmbeddingsService.Embeddings;

namespace EmbeddingsService.Webhooks;

/// <summary>Cuerpo de la notificación que se envía al cliente al finalizar un job.</summary>
public sealed class WebhookPayload
{
    public string WebhookId { get; set; } = string.Empty;
    public string JobId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public DateTimeOffset CompletedAt { get; set; }
    public string StatusUrl { get; set; } = string.Empty;
    public WebhookResult[]? Results { get; set; }
    public WebhookError? Error { get; set; }
    public JsonElement? Metadata { get; set; }
}

/// <summary>Resultado individual incluido en el webhook (vector opcional según configuración).</summary>
public sealed record WebhookResult(string Input, int Dimensions, float[]? Embedding);

public sealed record WebhookError(string Code, string Message);
