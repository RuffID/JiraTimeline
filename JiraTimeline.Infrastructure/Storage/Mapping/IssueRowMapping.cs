using System.Text.Json;
using JiraTimeline.Application.Models;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace JiraTimeline.Infrastructure.Storage.Mapping;

/// <summary>Правила хранения задачи.</summary>
public class IssueRowMapping : IEntityTypeConfiguration<IssueRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<IssueRow> builder)
    {
        builder.ToTable("Issues");
        builder.HasKey(row => row.Key);
        builder.HasIndex(row => row.JiraId).IsUnique();
        builder.Property(row => row.History).HasColumnType("jsonb").HasConversion(
            value => JsonSerializer.Serialize(value, JsonSerializerOptions.Default),
            json => JsonSerializer.Deserialize<StatusHistory>(json, JsonSerializerOptions.Default));
        builder.Property(row => row.Content).HasColumnType("jsonb").HasConversion(
            value => JsonSerializer.Serialize(value, JsonSerializerOptions.Default),
            json => JsonSerializer.Deserialize<IssueContent>(json, JsonSerializerOptions.Default));
        builder.HasIndex(row => row.Created);
        builder.HasIndex(row => row.Resolved);
        builder.HasMany(row => row.Entries).WithOne().HasForeignKey("IssueKey")
            .IsRequired().OnDelete(DeleteBehavior.Cascade);
    }
}
