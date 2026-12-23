using System.Text.Json;

namespace JiraTimeline.Application.Models;

/// <summary>Содержимое комментария, автор последней правки и ограничения видимости в Jira.</summary>
public record JiraNote(JiraBody? Body, DateTimeOffset? Created, DateTimeOffset? Updated,
    JiraAuthor? UpdateAuthor, JsonElement? Visibility, bool? JsdPublic);
