using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace JiraTimeline.Infrastructure.Storage.Mapping;

/// <summary>Отдельное хранилище изображений вне основной выборки отчёта.</summary>
public class AvatarMapping : IEntityTypeConfiguration<AvatarRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<AvatarRow> builder)
    {
        builder.ToTable("AuthorAvatars");
        builder.Property(row => row.ImageVersion)
            .HasComputedColumnSql("encode(sha256(\"Image\"), 'hex')", stored: true);
        builder.HasKey(row => row.Id);
    }
}
