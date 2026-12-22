using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace JiraTimeline.Infrastructure.Storage.Mapping;

/// <summary>Правила хранения списания.</summary>
public class EntryRowMapping : IEntityTypeConfiguration<EntryRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<EntryRow> builder)
    {
        builder.ToTable("Worklogs", table => table.HasCheckConstraint("PositiveSeconds", "\"Seconds\" > 0"));
        builder.HasIndex(row => row.Started);
        builder.HasIndex(row => row.AuthorId);
    }
}
