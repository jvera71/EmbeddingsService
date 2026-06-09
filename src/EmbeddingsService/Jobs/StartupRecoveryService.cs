using EmbeddingsService.Data;
using EmbeddingsService.Domain;
using Microsoft.EntityFrameworkCore;

namespace EmbeddingsService.Jobs;

/// <summary>
/// Al arrancar, aplica migraciones y reactiva a Pending los jobs que quedaron "en proceso"
/// (huérfanos) por un reinicio del servicio. El reencolado lo realiza el <see cref="JobDispatcher"/>.
/// </summary>
public sealed class StartupRecoveryService : IHostedService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<StartupRecoveryService> _logger;

    public StartupRecoveryService(
        IServiceScopeFactory scopeFactory,
        ILogger<StartupRecoveryService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        await db.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);

        // Los jobs que estaban "Processing" no terminaron (reinicio del servicio): vuelven a
        // Pending con NextAttemptAt = ahora. El JobDispatcher se encarga de reencolarlos.
        var now = DateTimeOffset.UtcNow;
        var orphans = await db.Jobs
            .Where(j => j.Status == JobStatus.Processing)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        foreach (var job in orphans)
        {
            job.Status = JobStatus.Pending;
            job.NextAttemptAt = now;
            job.UpdatedAt = now;
        }

        if (orphans.Count > 0)
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Recuperación de arranque: {Orphans} jobs 'Processing' reactivados a Pending.",
            orphans.Count);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
