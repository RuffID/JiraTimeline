namespace JiraTimeline.Application.Models;

/// <summary>Запись кэша, которая не передаётся браузеру как JSON.</summary>
public record AvatarSource(string Url, Avatar? Image, DateTimeOffset? Checked, bool Retry = false);
