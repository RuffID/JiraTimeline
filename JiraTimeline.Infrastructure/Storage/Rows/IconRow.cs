using JiraTimeline.Application.Models;

namespace JiraTimeline.Infrastructure.Storage.Rows;

/// <summary>Иконка из текущего справочника или отчёта. До первой загрузки заполнен только ключ.</summary>
public class IconRow
{
    public required string Site { get; init; }
    public required IconKind Kind { get; init; }
    public required string Id { get; init; }
    public byte[]? Image { get; set; }
    public string? ImageVersion { get; private set; }
    public string? MediaType { get; set; }
    public DateTimeOffset? LoadedAt { get; set; }
}
