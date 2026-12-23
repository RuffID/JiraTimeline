namespace JiraTimeline.Infrastructure.Storage.Rows;

/// <summary>До обработки хранит только адрес задачи и состояние повторов. После неё остаётся ключ дедупликации.</summary>
public class WebhookRow
{
    public required string Delivery { get; init; }
    public string? IssueId { get; init; }
    public DateTimeOffset Due { get; init; }
    public int Attempts { get; init; }
}
