using Microsoft.EntityFrameworkCore;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Реляционная модель последней успешной синхронизации.</summary>
public class TimelineContext(DbContextOptions<TimelineContext> options) : DbContext(options)
{
    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(TimelineContext).Assembly);
    }
}
