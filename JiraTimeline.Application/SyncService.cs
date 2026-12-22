using JiraTimeline.Application.Models;
using JiraTimeline.Application.Publishing;

namespace JiraTimeline.Application;

/// <summary>Отмечает плановую попытку и передаёт на публикацию только полностью прочитанные данные.</summary>
public class SyncService(
    IJiraSource source,
    IReportPublisher publisher,
    IScheduleStore schedule,
    SyncQueue queue,
    TimeProvider clock,
    ILogger<SyncService> logger)
{
    /// <summary>Публикует только целый отчёт. Команду принимает защищённая очередь.</summary>
    public async Task RunAsync(CancellationToken ct, bool projectsOnly = false)
    {
        SyncState job = queue.Current();
        if (job.ScheduledFor is DateOnly day)
        {
            await schedule.MarkAsync(day, ct);
        }

        if (job.RestoreVersion is Guid expected)
        {
            if (!await publisher.RestoreAsync(source.Site, expected, ct))
            {
                throw new InvalidOperationException("Копия устарела или отсутствует.");
            }

            logger.LogInformation("Администратор восстановил предыдущий отчёт");
            return;
        }

        IReadOnlyList<JiraProject> projects = await source.ReadProjectsAsync(ct);
        queue.ProjectsLoaded(projects.Count);
        if (projectsOnly)
        {
            await publisher.SaveProjectsAsync(source.Site, projects, ct);
            logger.LogInformation("Справочник проектов Jira загружен. Проектов {Projects}", projects.Count);
            return;
        }

        IReadOnlyList<JiraUser> directory = await source.ReadUsersAsync(ct);
        List<Issue> issues = [];
        await foreach (Issue issue in source.ReadAsync(ct))
        {
            issues.Add(issue);
            queue.Progress(issues.Count);
        }

        Report report = new(source.Site, clock.GetUtcNow(), issues, projects)
        {
            ScheduledFor = job.ScheduledFor
        };
        IReadOnlyCollection<JiraUser> users = CollectUsers(directory, issues);

        await publisher.ReplaceAsync(report, users, ct);

        string initiator = "Администратор";
        if (job.Scheduled)
        {
            initiator = "Планировщик";
        }

        logger.LogInformation("{Initiator} обновил отчёт. Проектов {Projects}, пользователей {Users}, задач {Count}, списаний {Entries}",
            initiator, projects.Count, users.Count, issues.Count, issues.Sum(issue => issue.Entries.Count));
    }

    /// <summary>Дополняет справочник участниками задач, сохраняя приоритет профиля из Jira.</summary>
    private static IReadOnlyCollection<JiraUser> CollectUsers(IReadOnlyList<JiraUser> directory, List<Issue> issues)
    {
        Dictionary<string, JiraUser> users = directory.ToDictionary(user => user.AccountId);
        foreach (Issue issue in issues)
        {
            if (issue.AssigneeId.Length > 0)
            {
                Include(new JiraUser(issue.AssigneeId, issue.Assignee, issue.AssigneeAvatarUrl,
                    AccountType: issue.AssigneeAccountType));
            }
        }

        foreach (var group in issues.SelectMany(issue => issue.Entries).GroupBy(entry => entry.AuthorId))
        {
            TimeEntry latest = group.MaxBy(entry => entry.Started)!;
            TimeEntry? avatar = group.Where(entry => !string.IsNullOrWhiteSpace(entry.AvatarUrl)).MaxBy(entry => entry.Started);
            TimeEntry? typed = group.Where(entry => entry.AuthorAccountType != null).MaxBy(entry => entry.Started);
            Include(new JiraUser(latest.AuthorId, latest.Author, avatar?.AvatarUrl, AccountType: typed?.AuthorAccountType));
        }

        return users.Values;

        void Include(JiraUser candidate)
        {
            if (!users.TryGetValue(candidate.AccountId, out JiraUser? current))
            {
                users.Add(candidate.AccountId, candidate);
                return;
            }

            if (string.IsNullOrWhiteSpace(current.AvatarUrl) && !string.IsNullOrWhiteSpace(candidate.AvatarUrl))
            {
                current = current with { AvatarUrl = candidate.AvatarUrl };
            }

            if (current.AccountType is null && candidate.AccountType is not null)
            {
                current = current with { AccountType = candidate.AccountType };
            }

            users[candidate.AccountId] = current;
        }
    }
}
