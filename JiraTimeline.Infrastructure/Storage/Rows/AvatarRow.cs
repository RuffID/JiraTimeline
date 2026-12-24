namespace JiraTimeline.Infrastructure.Storage.Rows;

/// <summary>Пользователь Jira и кэш аватара. У записей до первого обновления может отсутствовать имя.</summary>
public class AvatarRow
{
    public required string Id { get; init; }
    public required string Site { get; init; }
    public string? DisplayName { get; set; }
    public string? Url { get; set; }
    public byte[]? Image { get; set; }
    public string? ImageVersion { get; private set; }
    public string? MediaType { get; set; }
    public DateTimeOffset? Checked { get; set; }
    public bool? Active { get; set; }

    /// <summary>Тип учётной записи из Jira. У старых профилей неизвестен до обновления.</summary>
    public string? AccountType { get; set; }

    public bool Retry { get; set; }
}
