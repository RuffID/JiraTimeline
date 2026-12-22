using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace JiraTimeline.Infrastructure.Storage.Mapping;

/// <summary>Кэш не связан каскадным удалением с заменяемыми задачами и списаниями.</summary>
public class CommentMapping : IEntityTypeConfiguration<CommentRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<CommentRow> builder)
    {
        builder.ToTable("ViewedComments");
        builder.HasKey(row => new { row.Site, row.IssueId, row.WorklogId, row.Start, row.Descending });
    }
}
