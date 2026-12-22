namespace JiraTimeline.Application.Models;

/// <summary>Отличает подтверждённое отсутствие картинки от временного сбоя чтения.</summary>
public record AvatarDownload(Avatar? Image, bool Retry)
{
    public static AvatarDownload Failed { get; } = new(null, true);
    public static AvatarDownload Missing { get; } = new(null, false);
}
