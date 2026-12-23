namespace JiraTimeline.Application.Models;

/// <summary>Фиксированный набор доставок до запроса Jira. Более поздние события остаются в очереди.</summary>
public record WebhookBatch(string IssueId, string[] Deliveries, int Attempts);
