using System.Text.Json.Serialization;

namespace JiraTimeline.Application.Models;

/// <summary>Пользователь сайта Jira, в том числе без доступного аватара.</summary>
public record JiraUser(string AccountId, string DisplayName, [property: JsonIgnore] string? AvatarUrl,
    bool? Active = null, [property: JsonIgnore] string? AccountType = null);
