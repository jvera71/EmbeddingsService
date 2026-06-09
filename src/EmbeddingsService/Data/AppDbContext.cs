using EmbeddingsService.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace EmbeddingsService.Data;

/// <summary>
/// Contexto EF Core (SQLite) que persiste el estado de los jobs y el outbox de webhooks.
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<EmbeddingJob> Jobs => Set<EmbeddingJob>();

    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<EmbeddingJob>(e =>
        {
            e.ToTable("Jobs");
            e.HasKey(j => j.Id);
            e.Property(j => j.Id).HasMaxLength(64);
            e.Property(j => j.Model).HasMaxLength(128);
            e.Property(j => j.Status).HasConversion<string>().HasMaxLength(32);
            e.Property(j => j.IdempotencyKey).HasMaxLength(128);
            e.HasIndex(j => j.Status);
            e.HasIndex(j => new { j.Status, j.NextAttemptAt }); // consulta del JobDispatcher
            e.HasIndex(j => j.IdempotencyKey)
                .IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL"); // unicidad sólo entre claves presentes
            e.HasIndex(j => j.CreatedAt);
        });

        modelBuilder.Entity<WebhookDelivery>(e =>
        {
            e.ToTable("WebhookDeliveries");
            e.HasKey(w => w.Id);
            e.Property(w => w.Id).HasMaxLength(64);
            e.Property(w => w.JobId).HasMaxLength(64);
            e.Property(w => w.Url).HasMaxLength(2048);
            e.Property(w => w.Status).HasConversion<string>().HasMaxLength(32);
            e.HasIndex(w => new { w.Status, w.NextAttemptAt });
            e.HasIndex(w => w.JobId);
        });

        // SQLite no permite ORDER BY sobre DateTimeOffset; se persiste como ticks UTC
        // (INTEGER), lo que preserva el orden y la precisión y permite filtrar/ordenar.
        var dto = new ValueConverter<DateTimeOffset, long>(
            v => v.UtcTicks,
            v => new DateTimeOffset(v, TimeSpan.Zero));
        var dtoNullable = new ValueConverter<DateTimeOffset?, long?>(
            v => v.HasValue ? v.Value.UtcTicks : null,
            v => v.HasValue ? new DateTimeOffset(v.Value, TimeSpan.Zero) : null);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties())
            {
                if (property.ClrType == typeof(DateTimeOffset))
                    property.SetValueConverter(dto);
                else if (property.ClrType == typeof(DateTimeOffset?))
                    property.SetValueConverter(dtoNullable);
            }
        }
    }
}
