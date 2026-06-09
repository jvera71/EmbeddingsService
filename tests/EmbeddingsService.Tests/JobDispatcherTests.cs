using EmbeddingsService.Configuration;
using EmbeddingsService.Data;
using EmbeddingsService.Domain;
using EmbeddingsService.Jobs;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EmbeddingsService.Tests;

public sealed class JobDispatcherTests : IAsyncLifetime
{
    private SqliteConnection _conn = null!;
    private ServiceProvider _sp = null!;
    private RecordingQueue _queue = null!;
    private JobDispatcher _dispatcher = null!;

    public async Task InitializeAsync()
    {
        _conn = new SqliteConnection("Data Source=:memory:");
        _conn.Open(); // mantener abierta para conservar la BD en memoria

        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<WorkerOptions>(o =>
        {
            o.QueueCapacity = 100;
            o.VisibilityTimeoutSeconds = 60;
        });
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_conn));
        _sp = services.BuildServiceProvider();

        using (var scope = _sp.CreateScope())
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();

        _queue = new RecordingQueue();
        _dispatcher = new JobDispatcher(
            _sp.GetRequiredService<IServiceScopeFactory>(),
            _queue,
            _sp.GetRequiredService<IOptions<WorkerOptions>>(),
            _sp.GetRequiredService<ILogger<JobDispatcher>>());
    }

    public async Task DisposeAsync()
    {
        await _sp.DisposeAsync();
        _conn.Dispose();
    }

    private async Task<string> InsertJobAsync(JobStatus status, DateTimeOffset nextAttemptAt)
    {
        using var scope = _sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var job = new EmbeddingJob { Status = status, NextAttemptAt = nextAttemptAt, Model = "m", InputsJson = "[]" };
        db.Jobs.Add(job);
        await db.SaveChangesAsync();
        return job.Id;
    }

    private async Task<EmbeddingJob> GetJobAsync(string id)
    {
        using var scope = _sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Jobs.AsNoTracking().FirstAsync(j => j.Id == id);
    }

    [Fact]
    public async Task Dispatches_due_pending_job_and_claims_it()
    {
        var id = await InsertJobAsync(JobStatus.Pending, DateTimeOffset.UtcNow.AddMinutes(-1));

        await _dispatcher.DispatchDueAsync(CancellationToken.None);

        Assert.Contains(id, _queue.Enqueued);
        var job = await GetJobAsync(id);
        Assert.Equal(JobStatus.Pending, job.Status);               // sigue Pending hasta que el worker lo tome
        Assert.True(job.NextAttemptAt > DateTimeOffset.UtcNow);    // reclamado (visibility timeout)
    }

    [Fact]
    public async Task Does_not_dispatch_job_scheduled_in_the_future()
    {
        var id = await InsertJobAsync(JobStatus.Pending, DateTimeOffset.UtcNow.AddMinutes(10));

        await _dispatcher.DispatchDueAsync(CancellationToken.None);

        Assert.Empty(_queue.Enqueued);
    }

    [Fact]
    public async Task Claim_prevents_double_dispatch_on_second_cycle()
    {
        await InsertJobAsync(JobStatus.Pending, DateTimeOffset.UtcNow.AddMinutes(-1));

        await _dispatcher.DispatchDueAsync(CancellationToken.None);
        await _dispatcher.DispatchDueAsync(CancellationToken.None);

        Assert.Single(_queue.Enqueued); // sólo una vez: el claim mueve NextAttemptAt al futuro
    }

    [Fact]
    public async Task Does_not_dispatch_non_pending_jobs()
    {
        await InsertJobAsync(JobStatus.Processing, DateTimeOffset.UtcNow.AddMinutes(-1));
        await InsertJobAsync(JobStatus.Completed, DateTimeOffset.UtcNow.AddMinutes(-1));

        await _dispatcher.DispatchDueAsync(CancellationToken.None);

        Assert.Empty(_queue.Enqueued);
    }

    private sealed class RecordingQueue : IJobQueue
    {
        public List<string> Enqueued { get; } = new();
        public bool Full { get; set; }

        public ValueTask<bool> TryEnqueueAsync(string jobId, CancellationToken ct)
        {
            if (Full) return ValueTask.FromResult(false);
            Enqueued.Add(jobId);
            return ValueTask.FromResult(true);
        }

        public IAsyncEnumerable<string> DequeueAllAsync(CancellationToken ct)
            => throw new NotSupportedException();
    }
}
