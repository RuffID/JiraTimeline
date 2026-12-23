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
        await queue.ExecuteAsync(() => RunCommandAsync(ct, projectsOnly), false, ct);
    }

    /// <summary>При занятой очереди оставляет доставку в БД до следующего прохода.</summary>
    public Task<bool> TryWebhookAsync(string issueId, CancellationToken ct)
    {
        return queue.ExecuteAsync(() => RefreshByIdAsync(issueId, ct), true, ct);
    }

    /// <summary>Читает все доступные данные через обычный клиент Jira, включая оставшиеся после удаления записи.</summary>
    private async Task RefreshByIdAsync(string issueId, CancellationToken ct)
    {
        Guid version = await store.VersionAsync(source.Site, ct);
        Issue current = await source.ReadIssueAsync(issueId, issueId, ct);
        Issue? original = await store.IssueAsync(source.Site, current.Key, ct, issueId);
        await PublishIssueAsync(original, current, version, ct);
    }

    /// <summary>Обрабатывает задание после завершения предыдущей публикации.</summary>
    private async Task RunCommandAsync(CancellationToken ct, bool projectsOnly)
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
        SyncCheckpoint? checkpoint = null;
        string? warning = null;
        IReadOnlyCollection<JiraUser> users;
        if (previous is null)
        {
            List<UnavailableIssue> unavailable = [];
            await foreach (Issue issue in source.ReadAsync(ct, unavailable))
            {
                issues.Add(issue);
                queue.Progress(issues.Count);
            }

            users = CollectUsers(directory, issues, issues.SelectMany(issue => issue.Entries));
            if (unavailable.Count == 0)
            {
                checkpoint = new SyncCheckpoint(started, started, started);
            }
            else
            {
                // Пропуски могут быть старше окна частичного импорта. Следующая сверка должна быть полной.
                warning = await RecoverIssuesAsync(issues, unavailable, ct);
            }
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
            IEnumerable<TimeEntry> updates = changes.Worklogs.Where(pair => known.Contains(pair.Key))
                .SelectMany(pair => pair.Value);
            users = CollectUsers(directory, changes.Issues, fresh.Concat(updates));

            DateTimeOffset directoryStarted = previous.Directory;
            if (projects is not null)
            {
                directoryStarted = started;
            }

            checkpoint = new SyncCheckpoint(started, previous.Full, directoryStarted);
        }

        Report report = new(source.Site, clock.GetUtcNow(), issues, projects)
        {
            ScheduledFor = job.ScheduledFor,
            Warning = warning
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

    /// <summary>Оставляет прежние трудозатраты только для заново подтверждённых задач и доступных списаний.</summary>
    private async Task<string> RecoverIssuesAsync(List<Issue> issues, List<UnavailableIssue> unavailable, CancellationToken ct)
    {
        int loaded = issues.Count;
        if (loaded == 0)
        {
            throw SyncFailure.Invalid("Не удалось загрузить ни одной задачи Jira. Предыдущий отчёт сохранён.");
        }

        HashSet<string> keys = issues.Select(issue => issue.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        HashSet<string> worklogs = issues.SelectMany(issue => issue.Entries).Select(entry => entry.Id).ToHashSet();
        foreach (UnavailableIssue missing in unavailable)
        {
            ct.ThrowIfCancellationRequested();
            if (missing.VisibleWorklogs is null || keys.Contains(missing.Key))
            {
                continue;
            }

            Issue? prior = await store.IssueAsync(source.Site, missing.Key, ct, missing.Id);
            if (prior is null || prior.JiraId != missing.Id || prior.Key != missing.Key)
            {
                continue;
            }

            if (prior.Entries.Any(entry => !missing.VisibleWorklogs.Contains(entry.Id) || worklogs.Contains(entry.Id)))
            {
                continue;
            }

            // Доступ к задаче и списаниям не подтверждает доступ к прежним текстам и вложениям.
            List<TimeEntry> entries = prior.Entries.Select(entry => entry with { Comment = null, Note = null }).ToList();
            issues.Add(prior with { Entries = entries, Content = null, ContentRevision = null });
            keys.Add(prior.Key);
            worklogs.UnionWith(entries.Select(entry => entry.Id));
        }

        int retained = issues.Count - loaded;
        string summary = $"Обновление завершено с предупреждениями. Загружено задач {loaded}, не удалось обновить {unavailable.Count}.";
        if (retained > 0)
        {
            summary += $" Для {retained} сохранены прежние трудозатраты.";
        }

        if (retained < unavailable.Count)
        {
            summary += $" В отчёт не вошло задач {unavailable.Count - retained}.";
        }

        return summary;
    }

    /// <summary>Заменяет все списания одной задачи, не пропуская изменения других задач при следующем импорте.</summary>
    private async Task RefreshIssueAsync(IssueRefresh refresh, CancellationToken ct)
    {
        if (refresh.Version != await store.VersionAsync(source.Site, ct))
        {
            throw new InvalidOperationException("Версия отчёта изменилась до обновления задачи.");
        }

        Issue original = refresh.Original;
        Issue current = await source.ReadIssueAsync(original.Key, original.JiraId, ct);
        await PublishIssueAsync(original, current, refresh.Version, ct);
    }

    /// <summary>Публикует только изменившуюся задачу, оставляя контрольную точку общей сверки на месте.</summary>
    private async Task PublishIssueAsync(Issue? original, Issue current, Guid version, CancellationToken ct)
    {
        if (original is not null && IssueMerge.SameContent(original, current))
        {
            logger.LogInformation("Проверена одна задача Jira без изменений");
            return;
        }

        List<Issue> issues = [current];
        IReadOnlyCollection<JiraUser> users = CollectUsers([], issues, current.Entries);
        Report report = new(source.Site, clock.GetUtcNow(), issues, null);
        IReadOnlyList<Issue> originals = original is null ? [] : [original];
        await publisher.PublishAsync(new ImportBatch(report, users, Originals: originals, IssueVersion: version), ct);
        logger.LogInformation("Refreshed Jira issue with {Entries} worklogs", current.Entries.Count);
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
