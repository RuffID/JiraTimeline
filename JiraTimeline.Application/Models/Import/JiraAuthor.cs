namespace JiraTimeline.Application.Models;

/// <summary>Доступные сведения об авторе без ссылок, адреса почты и остальных полей профиля.</summary>
public record JiraAuthor(string? AccountId, string? DisplayName);
