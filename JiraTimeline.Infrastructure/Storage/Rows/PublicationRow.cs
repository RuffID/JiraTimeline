namespace JiraTimeline.Infrastructure.Storage.Rows;

/// <summary>Привязка базы к сайту, версия каталога и одна предыдущая публикация.</summary>
public class PublicationRow
{
    public int Id { get; init; } = 1;
    public required string Site { get; init; }
    public Guid Version { get; set; }
    public byte[]? Previous { get; set; }
    public DateTimeOffset? PreviousUpdated { get; set; }
    public string? Warning { get; set; }
}
