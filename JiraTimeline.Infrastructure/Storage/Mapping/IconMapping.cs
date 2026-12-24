using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace JiraTimeline.Infrastructure.Storage.Mapping;

/// <summary>Хранит изображения отдельно от заменяемых при импорте строк отчёта.</summary>
public class IconMapping : IEntityTypeConfiguration<IconRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<IconRow> builder)
    {
        builder.ToTable("JiraIcons");
        builder.Property(row => row.ImageVersion)
            .HasComputedColumnSql("encode(sha256(\"Image\"), 'hex')", stored: true);
        builder.HasKey(row => new { row.Site, row.Kind, row.Id });
        builder.Property(row => row.Kind).HasConversion<string>();
    }
}
