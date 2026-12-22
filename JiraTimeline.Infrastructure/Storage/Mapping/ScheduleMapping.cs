using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace JiraTimeline.Infrastructure.Storage.Mapping;

/// <summary>При отсутствии строки автоматическое обновление выключено.</summary>
public class ScheduleMapping : IEntityTypeConfiguration<ScheduleRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<ScheduleRow> builder)
    {
        builder.ToTable("SyncSchedule", table => table.HasCheckConstraint("OneSchedule", "\"Id\" = 1"));
        builder.Property(row => row.Id).ValueGeneratedNever();
    }
}
