using System.Text.Json.Serialization;

namespace JiraTimeline.Application.Models;

/// <summary>Один доступный администратору комментарий к задаче Jira.</summary>
public record IssueComment(string Id, string Author, DateTimeOffset Created, DateTimeOffset? Updated, string Text,
    string? AuthorId, [property: JsonIgnore] string? AvatarUrl,
    [property: JsonIgnore] string? AuthorAccountType = null);
