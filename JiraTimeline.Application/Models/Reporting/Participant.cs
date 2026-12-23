namespace JiraTimeline.Application.Models;

/// <summary>Участие в снимке и известный статус учётной записи Jira.</summary>
public record Participant(string Id, string Name, int Assigned, int Logs, bool? Active)
{
    /// <summary>В профиле известен адрес аватара. Сам адрес и содержимое картинки остаются на сервере.</summary>
    public bool HasAvatar { get; init; }
}
