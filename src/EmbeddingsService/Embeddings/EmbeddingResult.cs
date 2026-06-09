namespace EmbeddingsService.Embeddings;

/// <summary>Resultado de vectorizar un único texto.</summary>
public sealed record EmbeddingResult(string Input, int Dimensions, float[] Embedding);
