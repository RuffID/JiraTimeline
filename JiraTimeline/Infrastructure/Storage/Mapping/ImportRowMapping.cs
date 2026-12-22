using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace JiraTimeline.Infrastructure.Storage.Mapping;

/// <summary>Правила хранения снимка.</summary>
public class ImportRowMapping : IEntityTypeConfiguration<ImportRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<ImportRow> builder)
    {
        builder.ToTable("Imports", table => table.HasCheckConstraint("OneImport", "\"Id\" = 1"));
        builder.Property(row => row.Id).ValueGeneratedNever();
        builder.HasMany(row => row.Issues).WithOne().HasForeignKey("ImportId")
            .IsRequired().OnDelete(DeleteBehavior.Cascade);
    }
}
