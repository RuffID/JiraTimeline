using JiraTimeline.Application.Models;
using JiraTimeline.Application.Publishing;

namespace JiraTimeline.Application;

/// <summary>Отмечает плановую попытку и передаёт на публикацию только полностью прочитанные данные.</summary>
public class SyncService(
    IJiraSource source,
    IReportStore store,
    IReportPublisher publisher,
    IScheduleStore schedule,
    SyncQueue queue,
    TimeProvider clock,
    ILogger<SyncService> logger)
{
    /// <summary>Фиксирует начало прохода только при успешной публикации всех его частей.</summary>
    public async Task RunAsync(CancellationToken ct, bool projectsOnly = false)
    {
        SyncState job = queue.Current();
        if (job.IssueRefresh is { } refresh)
        {
            await RefreshIssueAsync(refresh, ct);
            return;
        }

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

        if (projectsOnly)
        {
            IReadOnlyList<JiraProject> initial = await source.ReadProjectsAsync(ct);
            queue.ProjectsLoaded(initial.Count);
            await publisher.SaveProjectsAsync(source.Site, initial, ct);
            logger.LogInformation("Справочник проектов Jira загружен. Проектов {Projects}", initial.Count);
            return;
        }

        DateTimeOffset started = clock.GetUtcNow();
        SyncCheckpoint? previous = await store.CheckpointAsync(source.Site, ct);
        if (job.Full || previous?.Started > started || started - previous?.Full >= TimeSpan.FromDays(7))
        {
            previous = null;
        }

        queue.SetMode(previous is null);
        IReadOnlyList<JiraProject>? projects = null;
        IReadOnlyList<JiraUser> directory = [];
        if (previous is null || started - previous.Directory >= TimeSpan.FromDays(1))
        {
            projects = await source.ReadProjectsAsync(ct);
            queue.ProjectsLoaded(projects.Count);
            directory = await source.ReadUsersAsync(ct);
        }

        List<Issue> issues = [];
        List<Issue>? originals = null;
        SyncCheckpoint checkpoint;
        IReadOnlyCollection<JiraUser> users;
        if (previous is null)
        {
            await foreach (Issue issue in source.ReadAsync(ct))
            {
                issues.Add(issue);
                queue.Progress(issues.Count);
            }

            checkpoint = new SyncCheckpoint(started, started, started);
            users = CollectUsers(directory, issues, issues.SelectMany(issue => issue.Entries));
        }
        else
        {
            // Журналы списаний не содержат последнюю минуту, а поиск Jira индексируется с задержкой.
            JiraChanges changes = await source.ChangesAsync(previous.Started.AddMinutes(-5), ct);
            List<Issue> existing = await store.AffectedAsync(source.Site, changes, ct);
            (issues, originals) = await IssueMerge.ApplyAsync(changes, existing, source, ct);
            queue.Progress(issues.Count);

            // Сохранённые в отчёте старые имена не должны подменять свежие профили Jira.
            HashSet<string?> known = existing.Select(issue => issue.JiraId).ToHashSet();
            IEnumerable<TimeEntry> fresh = issues.Where(issue => !known.Contains(issue.JiraId))
                .SelectMany(issue => issue.Entries);
            IEnumerable<TimeEntry> updates = changes.Worklogs.Where(pair => known.Contains(pair.Key)
                && !changes.Reopened.Contains(pair.Key)).SelectMany(pair => pair.Value);
            users = CollectUsers(directory, changes.Completed, fresh.Concat(updates));

            DateTimeOffset directoryStarted = previous.Directory;
            if (projects is not null)
            {
                directoryStarted = started;
            }

            checkpoint = new SyncCheckpoint(started, previous.Full, directoryStarted);
        }

        Report report = new(source.Site, clock.GetUtcNow(), issues, projects)
        {
            ScheduledFor = job.ScheduledFor
        };

        await publisher.PublishAsync(new ImportBatch(report, users, checkpoint, originals, previous?.Started), ct);
        queue.Published(report.Updated);

        string initiator = "Администратор";
        if (job.Scheduled)
        {
            initiator = "Планировщик";
        }

        logger.LogInformation("{Initiator} обновил отчёт. Полный импорт {Full}, получено проектов {Projects}, профилей {Users}, записано задач {Count}, списаний {Entries}",
            initiator, previous is null, projects?.Count, users.Count, issues.Count, issues.Sum(issue => issue.Entries.Count));
    }

    /// <summary>Заменяет все списания одной задачи, не пропуская изменения других задач при следующем импорте.</summary>
    private async Task RefreshIssueAsync(IssueRefresh refresh, CancellationToken ct)
    {
        if (refresh.Version != await store.VersionAsync(source.Site, ct))
        {
            throw new InvalidOperationException("Версия отчёта изменилась до обновления задачи.");
        }

        Issue original = refresh.Original;
        Issue? current = await source.ReadIssueAsync(original.Key, original.JiraId, ct);
        if (current is not null && IssueMerge.SameContent(original, current))
        {
            logger.LogInformation("Проверена одна задача Jira без изменений");
            return;
        }

        // Повторно открытая задача выходит из отчёта по завершённым задачам.
        List<Issue> issues = [];
        if (current is not null)
        {
            issues.Add(current);
        }

        IReadOnlyCollection<JiraUser> users = CollectUsers([], issues, current?.Entries ?? []);
        Report report = new(source.Site, clock.GetUtcNow(), issues, null);
        await publisher.PublishAsync(new ImportBatch(report, users, Originals: [original], IssueVersion: refresh.Version), ct);
        logger.LogInformation("Обновлена одна задача Jira. Осталась в отчёте {Completed}, списаний {Entries}",
            current is not null, current?.Entries.Count ?? 0);
    }

    /// <summary>Дополняет справочник участниками задач, сохраняя приоритет профиля из Jira.</summary>
    private static IReadOnlyCollection<JiraUser> CollectUsers(IReadOnlyList<JiraUser> directory,
        IReadOnlyList<Issue> issues, IEnumerable<TimeEntry> entries)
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

        foreach (var group in entries.GroupBy(entry => entry.AuthorId))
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
