using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Готовит замену снимка вне транзакции. Сетевая ошибка исключает запись.</summary>
public class SyncService(IJiraSource source, IReportStore store, SyncQueue queue,
    TimeProvider clock, ILogger<SyncService> logger)
{
    /// <summary>Публикует только целый отчёт. Команду принимает защищённая очередь.</summary>
    public async Task RunAsync(CancellationToken ct, bool projectsOnly = false)
    {
        IReadOnlyList<JiraProject> projects = await source.ReadProjectsAsync(ct);
        queue.ProjectsLoaded(projects.Count);
        if (projectsOnly)
        {
            await store.SaveProjectsAsync(source.Site, projects, ct);
            logger.LogInformation("Справочник проектов Jira загружен. Проектов {Projects}", projects.Count);
            return;
        }

        List<Issue> issues = [];
        await foreach (Issue issue in source.ReadAsync(ct))
        {
            issues.Add(issue);
            queue.Progress(issues.Count);
        }

        Report report = new(source.Site, clock.GetUtcNow(), issues, projects);
        await store.ReplaceAsync(report, ct);
        string initiator = "Администратор";
        if (queue.Current().Scheduled)
        {
            initiator = "Планировщик";
        }

        logger.LogInformation("{Initiator} обновил отчёт. Проектов {Projects}, задач {Count}, списаний {Entries}",
            initiator, projects.Count, issues.Count, issues.Sum(issue => issue.Entries.Count));
    }
}
