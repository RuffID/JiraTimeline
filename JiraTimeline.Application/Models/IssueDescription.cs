namespace JiraTimeline.Application.Models;

/// <summary>Приватное содержимое карточки. Пустое описание допустимо у существующей задачи.</summary>
public record IssueDescription(JiraBody? Body);
