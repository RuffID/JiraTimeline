namespace JiraTimeline.Application.Models;

/// <summary>Календарные границы браузера в UTC и смещение страницы задач.</summary>
public record ReportWindow(DateTimeOffset Start, DateTimeOffset End, bool Done, int Offset, Guid Version,
    bool Created = false, bool All = false)
{
    public const int PAGE_SIZE = 500;

    /// <summary>Без флагов отбор идёт по списаниям. Остальные режимы взаимоисключающие.</summary>
    public bool HasConflictingModes => Done && Created || All && (Done || Created);

    /// <summary>Проверяет дату события в полуоткрытом интервале отчёта.</summary>
    public bool Contains(DateTimeOffset? date)
    {
        return date >= Start && date < End;
    }
}
