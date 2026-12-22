namespace JiraTimeline.Infrastructure.Storage.Rows;

/// <summary>Ссылка на аватар текущего автора и результат ограниченной по времени загрузки.</summary>
public class AvatarRow
{
    public required string Id { get; init; }
    public required string Site { get; init; }
    public required string Url { get; init; }
    public byte[]? Image { get; set; }
    public string? MediaType { get; set; }
    public DateTimeOffset? Checked { get; set; }
}
