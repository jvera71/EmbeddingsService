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

public sealed class RetentionServiceTests : IAsyncLifetime
{
    private SqliteConnection _conn = null!;
    private ServiceProvider _sp = null!;
    private RetentionService _service = null!;

    public async Task InitializeAsync()
    {
        _conn = new SqliteConnection("Data Source=:memory:");
        _conn.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<RetentionOptions>(o =>
        {
            o.Enabled = true;
            o.ResultPayloadTtlHours = 1;
            o.JobTtlHours = 24;
            o.WebhookTtlHours = 24;
        });
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_conn));
        _sp = services.BuildServiceProvider();

        using (var scope = _sp.CreateScope())
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();

        _service = new RetentionService(
            _sp.GetRequiredService<IServiceScopeFactory>(),
            _sp.GetRequiredService<IOptions<RetentionOptions>>(),
            _sp.GetRequiredService<ILogger<RetentionService>>());
    }

    public async Task DisposeAsync()
    {
        await _sp.DisposeAsync();
        _conn.Dispose();
    }

    [Fact]
    public async Task Sweep_deletes_old_jobs_clears_payloads_and_keeps_recent()
    {
        var now = DateTimeOffset.UtcNow;

        var oldJob = NewJob(JobStatus.Completed, now.AddHours(-48), results: true);   // > JobTtl → borrar
        var midJob = NewJob(JobStatus.Completed, now.AddHours(-2), results: true);    // > PayloadTtl → vaciar vector
        var recentJob = NewJob(JobStatus.Completed, now.AddMinutes(-10), results: true); // reciente → intacto

        using (var scope = _sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Jobs.AddRange(oldJob, midJob, recentJob);
            db.WebhookDeliveries.AddRange(
                NewWebhook(WebhookDeliveryStatus.Delivered, now.AddHours(-48)),  // viejo → purgar
                NewWebhook(WebhookDeliveryStatus.Delivered, now.AddMinutes(-5))); // reciente → mantener
            await db.SaveChangesAsync();
        }

        await _service.SweepAsync(CancellationToken.None);

        using (var scope = _sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            Assert.Null(await db.Jobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == oldJob.Id));

            var mid = await db.Jobs.AsNoTracking().FirstAsync(j => j.Id == midJob.Id);
            Assert.Null(mid.ResultsJson); // vector vaciado, estado conservado
            Assert.Equal(JobStatus.Completed, mid.Status);

            var recent = await db.Jobs.AsNoTracking().FirstAsync(j => j.Id == recentJob.Id);
            Assert.NotNull(recent.ResultsJson);

            Assert.Equal(1, await db.WebhookDeliveries.CountAsync());
        }
    }

    private static EmbeddingJob NewJob(JobStatus status, DateTimeOffset completedAt, bool results) => new()
    {
        Status = status,
        Model = "m",
        InputsJson = "[\"x\"]",
        ResultsJson = results ? "[{\"input\":\"x\",\"dimensions\":1,\"embedding\":[0.1]}]" : null,
        CompletedAt = completedAt,
        CreatedAt = completedAt,
        UpdatedAt = completedAt
    };

    private static WebhookDelivery NewWebhook(WebhookDeliveryStatus status, DateTimeOffset updatedAt) => new()
    {
        JobId = "j",
        Url = "https://example.com/h",
        Status = status,
        UpdatedAt = updatedAt,
        CreatedAt = updatedAt
    };
}
