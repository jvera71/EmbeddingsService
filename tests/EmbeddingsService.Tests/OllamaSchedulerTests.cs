using EmbeddingsService.Configuration;
using EmbeddingsService.Diagnostics;
using EmbeddingsService.Embeddings;
using EmbeddingsService.Scheduling;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EmbeddingsService.Tests;

public sealed class OllamaSchedulerTests : IAsyncLifetime
{
    private readonly FakeEmbeddingProvider _fake = new();
    private OllamaScheduler _scheduler = null!;
    private ServiceProvider _sp = null!;

    public async Task InitializeAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<OllamaOptions>(o => o.HighPriorityQueueCapacity = 1000);
        services.AddSingleton<IEmbeddingProvider>(_fake);
        _sp = services.BuildServiceProvider();

        _scheduler = new OllamaScheduler(
            _sp.GetRequiredService<IServiceScopeFactory>(),
            _sp.GetRequiredService<IOptions<OllamaOptions>>(),
            new EmbeddingsMetrics(),
            _sp.GetRequiredService<ILogger<OllamaScheduler>>());

        await _scheduler.StartAsync(CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        await _scheduler.StopAsync(CancellationToken.None);
        await _sp.DisposeAsync();
    }

    [Fact]
    public async Task Realtime_requests_run_one_at_a_time()
    {
        var tasks = Enumerable.Range(0, 25)
            .Select(i => _scheduler.SubmitAsync($"rt-{i}", null, OllamaPriority.Realtime, CancellationToken.None))
            .ToArray();

        await Task.WhenAll(tasks);

        Assert.Equal(1, _fake.MaxObservedConcurrency);
        Assert.All(tasks, t => Assert.Equal(3, t.Result.Dimensions));
    }

    [Fact]
    public async Task Batch_submit_returns_a_result_per_input_in_a_single_call()
    {
        var inputs = new[] { "a", "b", "c", "d" };

        var results = await _scheduler.SubmitBatchAsync(inputs, null, OllamaPriority.Realtime, CancellationToken.None);

        Assert.Equal(4, results.Count);
        Assert.Equal(inputs, results.Select(r => r.Input).ToArray());
        Assert.Equal(1, _fake.MaxObservedConcurrency); // un único lote = una sola llamada
    }

    [Fact]
    public async Task Background_requests_run_one_at_a_time()
    {
        var tasks = Enumerable.Range(0, 25)
            .Select(i => _scheduler.SubmitAsync($"bg-{i}", null, OllamaPriority.Background, CancellationToken.None))
            .ToArray();

        await Task.WhenAll(tasks);

        Assert.Equal(1, _fake.MaxObservedConcurrency);
    }

    [Fact]
    public async Task Realtime_preempts_running_background_work()
    {
        var backgroundEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _fake.Behavior = async (input, ct) =>
        {
            if (input.StartsWith("bg"))
            {
                backgroundEntered.TrySetResult();
                // Inferencia larga, preemptible: espera hasta ser cancelada.
                await Task.Delay(Timeout.Infinite, ct);
            }
            return new float[] { 1f, 2f, 3f };
        };

        // Lanza el background y espera a que esté efectivamente ejecutándose en el "motor".
        var backgroundTask = _scheduler.SubmitAsync("bg-1", null, OllamaPriority.Background, CancellationToken.None);
        await backgroundEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // El trabajo en tiempo real debe preemptar al background y completarse.
        var realtime = await _scheduler
            .SubmitAsync("rt-1", null, OllamaPriority.Realtime, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(3, realtime.Dimensions);

        // El background preemptido debe señalizarse como tal (para reencolar sin penalización).
        await Assert.ThrowsAsync<OllamaPreemptedException>(() => backgroundTask);

        // Nunca hubo solapamiento.
        Assert.Equal(1, _fake.MaxObservedConcurrency);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_reported_as_preemption()
    {
        using var cts = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _fake.Behavior = async (input, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return Array.Empty<float>();
        };

        var task = _scheduler.SubmitAsync("bg-cancel", null, OllamaPriority.Background, cts.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        cts.Cancel();

        // Cancelación del llamante => OperationCanceledException, NO OllamaPreemptedException.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public async Task Stops_gracefully_cancelling_inflight_work()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _fake.Behavior = async (_, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct); // se queda hasta el apagado
            return Array.Empty<float>();
        };

        var inflight = _scheduler.SubmitAsync("bg-blocking", null, OllamaPriority.Background, CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await _scheduler.StopAsync(CancellationToken.None);
        sw.Stop();

        // El apagado no se cuelga (el bucle observa la cancelación) y el trabajo en vuelo se cancela.
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"StopAsync tardó {sw.Elapsed}");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => inflight);
    }

    [Fact]
    public async Task Queue_full_throws_for_realtime()
    {
        // Cola de capacidad mínima y un trabajo que la bloquea ocupando al planificador.
        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<OllamaOptions>(o => o.HighPriorityQueueCapacity = 1);
        services.AddSingleton<IEmbeddingProvider>(_fake);
        using var sp = services.BuildServiceProvider();

        var blocker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _fake.Behavior = async (input, ct) =>
        {
            entered.TrySetResult();
            await blocker.Task.WaitAsync(ct);
            return new float[] { 1f };
        };

        var scheduler = new OllamaScheduler(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<IOptions<OllamaOptions>>(),
            new EmbeddingsMetrics(),
            sp.GetRequiredService<ILogger<OllamaScheduler>>());
        await scheduler.StartAsync(CancellationToken.None);
        try
        {
            // 1) Ocupa al planificador (sale de la cola y se queda corriendo).
            var running = scheduler.SubmitAsync("rt-running", null, OllamaPriority.Realtime, CancellationToken.None);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // 2) Llena la cola (capacidad 1).
            var queued = scheduler.SubmitAsync("rt-queued", null, OllamaPriority.Realtime, CancellationToken.None);

            // 3) El siguiente debe rechazarse por cola llena.
            await Assert.ThrowsAsync<OllamaQueueFullException>(() =>
                scheduler.SubmitAsync("rt-rejected", null, OllamaPriority.Realtime, CancellationToken.None));

            blocker.TrySetResult();
            await Task.WhenAll(running, queued).WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await scheduler.StopAsync(CancellationToken.None);
        }
    }
}
