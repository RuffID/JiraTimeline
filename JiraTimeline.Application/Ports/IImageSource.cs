using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Читает иконки и изображения из закрытого API Jira.</summary>
public interface IImageSource
{
    Task<JiraImage?> TypeIconAsync(string id, CancellationToken ct);
    Task<JiraImage?> ProjectIconAsync(string id, CancellationToken ct);
    Task<JiraImage?> AttachmentAsync(string key, string name, CancellationToken ct);
}
