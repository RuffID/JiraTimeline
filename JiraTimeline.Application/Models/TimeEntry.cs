using System.Text.Json.Serialization;

namespace JiraTimeline.Application.Models;

/// <summary>Списание из Jira. Комментарий и адрес изображения исключены из общего JSON.</summary>
public record TimeEntry(string Id, DateTimeOffset Started, int Seconds, string AuthorId, string Author,
    [property: JsonIgnore] string? Comment = null, [property: JsonIgnore] string? AvatarUrl = null,
    [property: JsonIgnore] string? AuthorAccountType = null)
{
    /// <summary>Комментарий и сведения о правке из снимка, независимо от просмотренного текста.</summary>
    [JsonIgnore]
    public JiraNote? Note { get; init; }
}
