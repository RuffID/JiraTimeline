namespace JiraTimeline.Application.Models;

/// <summary>Календарные границы браузера в UTC и смещение страницы задач.</summary>
public record ReportWindow(DateTimeOffset Start, DateTimeOffset End, bool Done, int Offset, Guid Version,
    bool Created = false)
{
    public const int PAGE_SIZE = 500;
}
