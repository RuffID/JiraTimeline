using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace JiraTimeline.Infrastructure.Storage.Mapping;

/// <summary>Одна доставка на привязанный к БД сайт. Выполненные доставки исключены из индекса очереди.</summary>
public class WebhookRowMapping : IEntityTypeConfiguration<WebhookRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<WebhookRow> builder)
    {
        builder.ToTable("JiraWebhooks");
        builder.HasKey(row => row.Delivery);
        builder.Property(row => row.Delivery).HasMaxLength(64);
        builder.Property(row => row.IssueId).HasMaxLength(19);
        builder.HasIndex(row => new { row.Due, row.IssueId }).HasFilter("\"IssueId\" IS NOT NULL");
    }
}
