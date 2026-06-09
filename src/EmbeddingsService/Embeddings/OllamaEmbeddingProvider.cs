using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using EmbeddingsService.Configuration;
using Microsoft.Extensions.Options;

namespace EmbeddingsService.Embeddings;

/// <summary>
/// Implementación de <see cref="IEmbeddingProvider"/> sobre la API HTTP de Ollama.
/// Usa el endpoint por lotes <c>/api/embed</c> y, si no está disponible (Ollama antiguo),
/// recurre a <c>/api/embeddings</c> texto a texto. La serialización (concurrencia = 1) la
/// garantiza OllamaScheduler, único invocador de este proveedor.
/// </summary>
public sealed class OllamaEmbeddingProvider : IEmbeddingProvider
{
    private readonly HttpClient _http;
    private readonly OllamaOptions _options;
    private readonly ILogger<OllamaEmbeddingProvider> _logger;
    private bool _batchEndpointUnavailable;

    public OllamaEmbeddingProvider(
        HttpClient http,
        IOptions<OllamaOptions> options,
        ILogger<OllamaEmbeddingProvider> logger)
    {
        _http = http;
        _options = options.Value;
        _logger = logger;
    }

    public string DefaultModel => _options.Model;

    public async Task<IReadOnlyList<EmbeddingResult>> GenerateBatchAsync(
        IReadOnlyList<string> inputs, string? model, CancellationToken ct)
    {
        if (inputs is null || inputs.Count == 0)
            throw new ArgumentException("El lote de entrada no puede estar vacío.", nameof(inputs));
        if (inputs.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Ningún texto de entrada puede estar vacío.", nameof(inputs));

        var usedModel = string.IsNullOrWhiteSpace(model) ? _options.Model : model!;

        if (!_batchEndpointUnavailable)
        {
            var batch = await TryBatchAsync(inputs, usedModel, ct).ConfigureAwait(false);
            if (batch is not null)
                return batch;
        }

        return await PerInputFallbackAsync(inputs, usedModel, ct).ConfigureAwait(false);
    }

    /// <summary>Intenta <c>/api/embed</c>. Devuelve null si el endpoint no existe (fallback).</summary>
    private async Task<IReadOnlyList<EmbeddingResult>?> TryBatchAsync(
        IReadOnlyList<string> inputs, string model, CancellationToken ct)
    {
        var request = new OllamaEmbedRequest(model, inputs.ToArray());
        using var response = await _http.PostAsJsonAsync("/api/embed", request, ct).ConfigureAwait(false);

        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            _logger.LogWarning("Ollama no expone /api/embed; se usará /api/embeddings (texto a texto).");
            _batchEndpointUnavailable = true;
            return null;
        }

        response.EnsureSuccessStatusCode();

        var payload = await response.Content
            .ReadFromJsonAsync<OllamaEmbedResponse>(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Respuesta vacía de Ollama (/api/embed).");

        if (payload.Embeddings is null || payload.Embeddings.Length != inputs.Count)
            throw new InvalidOperationException(
                $"Ollama devolvió {payload.Embeddings?.Length ?? 0} vectores para {inputs.Count} entradas.");

        var results = new EmbeddingResult[inputs.Count];
        for (var i = 0; i < inputs.Count; i++)
        {
            var vector = Finalize(payload.Embeddings[i]);
            results[i] = new EmbeddingResult(inputs[i], vector.Length, vector);
        }
        return results;
    }

    private async Task<IReadOnlyList<EmbeddingResult>> PerInputFallbackAsync(
        IReadOnlyList<string> inputs, string model, CancellationToken ct)
    {
        var results = new EmbeddingResult[inputs.Count];
        for (var i = 0; i < inputs.Count; i++)
        {
            var request = new OllamaEmbeddingRequest(model, inputs[i]);
            using var response = await _http.PostAsJsonAsync("/api/embeddings", request, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var payload = await response.Content
                .ReadFromJsonAsync<OllamaEmbeddingResponse>(ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Respuesta vacía de Ollama (/api/embeddings).");

            if (payload.Embedding is null || payload.Embedding.Length == 0)
                throw new InvalidOperationException("Ollama no devolvió un vector.");

            var vector = Finalize(payload.Embedding);
            results[i] = new EmbeddingResult(inputs[i], vector.Length, vector);
        }
        return results;
    }

    public async Task<bool> IsHealthyAsync(CancellationToken ct)
    {
        try
        {
            using var response = await _http.GetAsync("/api/tags", ct).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Ollama no está accesible en {BaseUrl}", _options.BaseUrl);
            return false;
        }
    }

    private float[] Finalize(float[] vector)
        => _options.NormalizeVectors ? NormalizeL2(vector) : vector;

    private static float[] NormalizeL2(float[] vector)
    {
        double sum = 0;
        foreach (var v in vector) sum += (double)v * v;
        var norm = Math.Sqrt(sum);
        if (norm == 0) return vector;
        var result = new float[vector.Length];
        for (var i = 0; i < vector.Length; i++)
            result[i] = (float)(vector[i] / norm);
        return result;
    }

    private sealed record OllamaEmbedRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("input")] string[] Input);

    private sealed record OllamaEmbedResponse(
        [property: JsonPropertyName("embeddings")] float[][]? Embeddings);

    private sealed record OllamaEmbeddingRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("prompt")] string Prompt);

    private sealed record OllamaEmbeddingResponse(
        [property: JsonPropertyName("embedding")] float[]? Embedding);
}
