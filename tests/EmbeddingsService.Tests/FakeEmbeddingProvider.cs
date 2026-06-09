using EmbeddingsService.Embeddings;

namespace EmbeddingsService.Tests;

/// <summary>
/// Fake de Ollama para tests. Registra la concurrencia máxima observada (para verificar
/// que el planificador nunca ejecuta más de una inferencia a la vez) y permite inyectar
/// un comportamiento por petición (p. ej. simular una inferencia larga y preemptible).
/// </summary>
public sealed class FakeEmbeddingProvider : IEmbeddingProvider
{
    private int _current;
    private int _maxObserved;

    /// <summary>Concurrencia máxima observada dentro de <see cref="GenerateAsync"/>.</summary>
    public int MaxObservedConcurrency => Volatile.Read(ref _maxObserved);

    /// <summary>Comportamiento por input. Por defecto: pequeña latencia y vector fijo.</summary>
    public Func<string, CancellationToken, Task<float[]>> Behavior { get; set; } =
        async (_, ct) =>
        {
            await Task.Delay(30, ct);
            return new float[] { 0.1f, 0.2f, 0.3f };
        };

    public string DefaultModel => "fake-model";

    public async Task<IReadOnlyList<EmbeddingResult>> GenerateBatchAsync(
        IReadOnlyList<string> inputs, string? model, CancellationToken ct)
    {
        // Una llamada por lote (refleja la unidad de trabajo del planificador).
        var current = Interlocked.Increment(ref _current);
        UpdateMax(current);
        try
        {
            var results = new List<EmbeddingResult>(inputs.Count);
            foreach (var input in inputs)
            {
                var vector = await Behavior(input, ct).ConfigureAwait(false);
                results.Add(new EmbeddingResult(input, vector.Length, vector));
            }
            return results;
        }
        finally
        {
            Interlocked.Decrement(ref _current);
        }
    }

    public Task<bool> IsHealthyAsync(CancellationToken ct) => Task.FromResult(true);

    private void UpdateMax(int value)
    {
        int cur;
        do
        {
            cur = Volatile.Read(ref _maxObserved);
            if (value <= cur) return;
        }
        while (Interlocked.CompareExchange(ref _maxObserved, value, cur) != cur);
    }
}
