using EmbeddingsService.Embeddings;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace EmbeddingsService.Health;

/// <summary>Health check de readiness: verifica que Ollama está accesible.</summary>
public sealed class OllamaHealthCheck : IHealthCheck
{
    private readonly IEmbeddingProvider _provider;

    public OllamaHealthCheck(IEmbeddingProvider provider) => _provider = provider;

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var healthy = await _provider.IsHealthyAsync(cancellationToken).ConfigureAwait(false);
        return healthy
            ? HealthCheckResult.Healthy("Ollama accesible.")
            : HealthCheckResult.Unhealthy("Ollama no responde.");
    }
}
