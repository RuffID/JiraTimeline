using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace JiraTimeline.Infrastructure.Storage.Mapping;

/// <summary>Разрешает одну привязку и отслеживает конкурентную публикацию.</summary>
public class PublicationMapping : IEntityTypeConfiguration<PublicationRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<PublicationRow> builder)
    {
        builder.ToTable("Publication", table => table.HasCheckConstraint("OnePublication", "\"Id\" = 1"));
        builder.Property(row => row.Id).ValueGeneratedNever();
        builder.Property(row => row.Version).IsConcurrencyToken();
    }
}
