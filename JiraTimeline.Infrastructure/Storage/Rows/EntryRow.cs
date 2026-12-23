using System.Text.Json.Serialization;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Infrastructure.Storage.Rows;

/// <summary>Затраты одного автора, привязанные к задаче.</summary>
public class EntryRow
{
    public required string Id { get; init; }
    public required DateTimeOffset Started { get; init; }
    public required int Seconds { get; init; }
    public required string AuthorId { get; init; }
    public required string Author { get; init; }
    public JiraNote? Note { get; init; }
    // Старое поле остаётся в БД для совместимости. В архив и кэш его содержимое не переносим.
    [JsonIgnore]
    public string? Comment { get; init; }
}
