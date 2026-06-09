namespace EmbeddingsService.Jobs;

/// <summary>Cálculo del retardo de backoff entre reintentos de inferencia.</summary>
public static class RetryBackoff
{
    /// <summary>
    /// Devuelve el retardo para el reintento indicado (1-based). Si <paramref name="attempt"/>
    /// excede la tabla, se usa el último valor. Tabla vacía ⇒ 30 s por defecto.
    /// </summary>
    public static TimeSpan ForAttempt(int attempt, IReadOnlyList<int> scheduleSeconds)
    {
        if (scheduleSeconds is null || scheduleSeconds.Count == 0)
            return TimeSpan.FromSeconds(30);

        var index = Math.Clamp(attempt - 1, 0, scheduleSeconds.Count - 1);
        return TimeSpan.FromSeconds(Math.Max(0, scheduleSeconds[index]));
    }
}
