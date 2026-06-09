using EmbeddingsService.Jobs;

namespace EmbeddingsService.Tests;

public sealed class RetryBackoffTests
{
    private static readonly int[] Schedule = { 10, 30, 120 };

    [Theory]
    [InlineData(1, 10)]
    [InlineData(2, 30)]
    [InlineData(3, 120)]
    [InlineData(5, 120)] // por encima de la tabla ⇒ último valor
    public void ForAttempt_uses_schedule_and_clamps(int attempt, int expectedSeconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), RetryBackoff.ForAttempt(attempt, Schedule));
    }

    [Fact]
    public void ForAttempt_empty_schedule_defaults_to_30s()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), RetryBackoff.ForAttempt(1, Array.Empty<int>()));
    }
}
