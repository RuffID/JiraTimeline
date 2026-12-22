namespace JiraTimeline.Application.Models;

/// <summary>Счётчики и варианты фильтров по всему снимку без выгрузки истории списаний.</summary>
public record ReportIndex(int Tasks, int Entries, int Users, bool Unassigned,
    List<Participant> Participants, List<IssueLabels> Labels);
