using System.Text.Json;

namespace EmbeddingsService.Api;

// ----- Generación inmediata -----

public sealed record ImmediateEmbeddingRequest(string? Input, string? Model);

public sealed record ImmediateEmbeddingResponse(
    string Model,
    int Dimensions,
    float[] Embedding);

// ----- Generación diferida -----

public sealed record CreateJobRequest(
    string? Input,
    List<string>? Inputs,
    string? Model,
    string? CallbackUrl,
    JsonElement? Metadata);

public sealed record CreateJobResponse(
    string JobId,
    string Status,
    string StatusUrl,
    DateTimeOffset CreatedAt);

// ----- Consulta de estado -----

public sealed record JobResultDto(string Input, int Dimensions, float[] Embedding);

public sealed record JobStatusResponse(
    string JobId,
    string Status,
    string Model,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    JobResultDto[]? Results,
    JobErrorDto? Error,
    JsonElement? Metadata);

public sealed record JobErrorDto(string Code, string Message);

public sealed record ErrorResponse(string Code, string Message);

// ----- Consulta de estado por lote (P1.3) -----

public sealed record BatchJobStatusResponse(JobStatusResponse[] Results, string[] NotFound);

// ----- Gestión de webhook (P1.2) -----

public sealed record UpdateWebhookRequest(string? CallbackUrl);

public sealed record UpdateWebhookResponse(string JobId, string CallbackUrl);

public sealed record WebhookTestRequest(string? CallbackUrl);

public sealed record WebhookTestResponse(string WebhookId, string Status);
