namespace JiraTimeline.Application.Models;

/// <summary>Ранее запрошенные изображения, которым нужна фоновая сверка с Jira.</summary>
public record ImageRefreshBatch(List<IconKey> Icons, List<string> Avatars);
