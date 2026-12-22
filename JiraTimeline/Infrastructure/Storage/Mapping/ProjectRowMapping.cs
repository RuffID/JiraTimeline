using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace JiraTimeline.Infrastructure.Storage.Mapping;

/// <summary>Сохраняет уникальные идентификаторы и ключи в пределах активного каталога.</summary>
public class ProjectRowMapping : IEntityTypeConfiguration<ProjectRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<ProjectRow> builder)
    {
        builder.ToTable("Projects");
        builder.HasKey(row => row.Id);
        builder.HasIndex(row => row.Key).IsUnique();
    }
}
