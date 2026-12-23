namespace JiraTimeline.Application.Models;

/// <summary>Приватная часть снимка задачи. Списки полные в границах доступа учётной записи Jira.</summary>
public record IssueContent(JiraBody? Description, JiraAuthor? Creator, DateTimeOffset? Updated,
    IReadOnlyList<JiraDiscussionItem> Comments, IReadOnlyList<JiraAttachment> Attachments);
