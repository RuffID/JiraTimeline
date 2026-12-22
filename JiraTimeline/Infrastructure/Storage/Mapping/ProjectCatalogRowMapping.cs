using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace JiraTimeline.Infrastructure.Storage.Mapping;

/// <summary>Один справочник на экземпляр приложения, независимо от загрузки задач.</summary>
public class ProjectCatalogRowMapping : IEntityTypeConfiguration<ProjectCatalogRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<ProjectCatalogRow> builder)
    {
        builder.ToTable("ProjectCatalog", table => table.HasCheckConstraint("OneCatalog", "\"Id\" = 1"));
        builder.Property(row => row.Id).ValueGeneratedNever();
        builder.HasMany(row => row.Projects).WithOne().HasForeignKey("CatalogId")
            .IsRequired().OnDelete(DeleteBehavior.Cascade);
    }
}
