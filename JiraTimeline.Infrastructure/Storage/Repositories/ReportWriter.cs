using EFCoreLibrary.Abstractions.Database.Repository.Base;
using JiraTimeline.Application.Models;
using JiraTimeline.Application.Publishing;
using JiraTimeline.Domain;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Заменяет граф данных и архив в открытой транзакции публикации.</summary>
public class ReportWriter(
    IContextQueryRepository<ImportRow, TimelineContext> imports,
    IContextCreateItemRepository<ImportRow, TimelineContext> writer,
    IssueDeltaWriter delta,
    IContextQueryRepository<ProjectCatalogRow, TimelineContext> catalogs,
    IContextCreateItemRepository<ProjectCatalogRow, TimelineContext> catalogWriter,
    IContextQueryRepository<PublicationRow, TimelineContext> publications,
    IContextQueryRepository<ScheduleRow, TimelineContext> schedules,
    IContextQueryRepository<CommentRow, TimelineContext> viewed,
    IContextQueryRepository<IconRow, TimelineContext> icons,
    IContextCreateItemRepository<IconRow, TimelineContext> iconWriter) : IReportWriter
{
    /// <inheritdoc />
    public async Task<Guid> StageProjectsAsync(string site, IReadOnlyList<JiraProject> projects, CancellationToken ct)
    {
        Guid version = Guid.NewGuid();
        int changed = await publications.Query().Where(row => row.Site == site)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Version, version), ct);
        if (changed != 1)
        {
            throw new InvalidOperationException("Не найдена привязка текущего сайта.");
        }

        await StageCatalogAsync(site, projects, ct);
        return version;
    }

    /// <inheritdoc />
    public async Task<Guid?> StageReportAsync(ImportBatch batch, CancellationToken ct)
    {
        Report report = batch.Report;
        if (batch.IssueVersion is not null)
        {
            bool changesImport = report.Projects is not null || report.ScheduledFor is not null
                || batch.Checkpoint is not null || batch.ExpectedStart is not null;
            bool insert = batch.Originals is [] && report.Issues is [Issue added] && !string.IsNullOrWhiteSpace(added.JiraId);
            if (changesImport || batch.IssueVersion == Guid.Empty || !insert && batch.Originals is not [_]
                || report.Issues.Count > 1)
            {
                throw new InvalidOperationException("Недопустимый состав обновления одной задачи.");
            }

            if (batch.Originals is [Issue original] && report.Issues is [Issue updated]
                && (original.JiraId != null && original.JiraId != updated.JiraId
                || original.JiraId == null && original.Key != updated.Key))
            {
                throw new InvalidOperationException("Обновление относится к другой задаче.");
            }
        }
        else if (batch.Originals is null)
        {
            ArgumentNullException.ThrowIfNull(report.Projects);
        }
        else if (batch.Checkpoint is null || batch.ExpectedStart is null)
        {
            throw new InvalidOperationException("Для частичной загрузки требуется исходная точка синхронизации.");
        }

        ImportRow snapshot = new()
        {
            Site = report.Site,
            SyncStarted = batch.Checkpoint?.Started,
            FullStarted = batch.Checkpoint?.Full,
            DirectoryStarted = batch.Checkpoint?.Directory,
            Updated = report.Updated ?? throw new InvalidOperationException("Отсутствует дата импорта."),
            Issues = report.Issues.Select(ToRow).ToList()
        };

        return await PublishAsync(snapshot, report.Projects, false, ct, batch.IssueVersion, batch);
    }

    /// <inheritdoc />
    public async Task MarkSuccessAsync(DateOnly day, DateTimeOffset completed, CancellationToken ct)
    {
        await schedules.Query().ExecuteUpdateAsync(setters => setters.SetProperty(row => row.LastSuccess, day)
            .SetProperty(row => row.CompletedAt, completed), ct);
    }

    /// <inheritdoc />
    public async Task<Guid?> StageRestoreAsync(string site, Guid expected, CancellationToken ct)
    {
        byte[]? previous = await publications.Query(asNoTracking: true)
            .Where(row => row.Site == site && row.Version == expected)
            .Select(row => row.Previous).SingleOrDefaultAsync(ct);
        if (previous is null)
        {
            return null;
        }

        ReportArchive archive = ReportArchive.Unpack(previous, site);
        return await PublishAsync(archive.Snapshot, archive.Projects, true, ct, expected);
    }

    /// <summary>Архивирует целый отчёт до записи изменений. Пустая проверка не вытесняет резервную копию.</summary>
    private async Task<Guid?> PublishAsync(ImportRow snapshot, IReadOnlyList<JiraProject>? projects, bool restore,
        CancellationToken ct, Guid? expected = null, ImportBatch? batch = null)
    {
        string site = snapshot.Site;
        IQueryable<ImportRow> current = imports.Query(asNoTracking: true).Where(row => row.Site == site);
        IReadOnlyList<Issue>? originals = batch?.Originals;
        if (originals is { Count: 0 } && snapshot.Issues.Count == 0)
        {
            if (projects is null)
            {
                await AdvanceAsync(snapshot, batch!.ExpectedStart, ct);
                return null;
            }

            List<JiraProject> saved = await ProjectsAsync(site, ct);
            if (saved.ToHashSet().SetEquals(projects))
            {
                // Справочник пользователей мог измениться. Сбрасываем клиентский индекс без замены архива.
                Guid catalogVersion = Guid.NewGuid();
                await publications.Query().Where(row => row.Site == site)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Version, catalogVersion), ct);
                await AdvanceAsync(snapshot, batch!.ExpectedStart, ct);
                return catalogVersion;
            }
        }

        Guid version = expected ?? await publications.Query(asNoTracking: true)
            .Where(row => row.Site == site).Select(row => row.Version).SingleAsync(ct);
        var old = await current.Select(row => new
        {
            row.Updated,
            row.SyncStarted,
            Tasks = row.Issues.Count,
            Logs = row.Issues.SelectMany(issue => issue.Entries).Count()
        }).SingleOrDefaultAsync(ct);

        // Пока нет полной основы, вебхук не должен вытеснить копию, на которую указывает предупреждение.
        bool preserveBackup = batch?.IssueVersion is not null && old is { SyncStarted: null }
            && await publications.Query(asNoTracking: true)
                .AnyAsync(row => row.Site == site && row.Version == version && row.Warning != null && row.Previous != null, ct);
        byte[]? previous = null;
        string? warning = batch?.Report.Warning;
        if (old is not null && !preserveBackup)
        {
            List<JiraProject> catalog = await ProjectsAsync(site, ct);
            IAsyncEnumerable<IssueRow> stream = ArchiveIssues(current).AsAsyncEnumerable();
            previous = await ReportArchive.PackAsync(site, old.Updated, stream, catalog, ct);
            if (!restore)
            {
                int tasks = snapshot.Issues.Count;
                int logs = snapshot.Issues.Sum(issue => issue.Entries.Count);
                if (originals is not null)
                {
                    tasks += old.Tasks - originals.Count;
                    logs += old.Logs - originals.Sum(issue => issue.Entries.Count);
                }

                string? decrease = Publication.Compare(old.Tasks, old.Logs, tasks, logs);
                if (decrease is not null)
                {
                    warning = string.Join(" ", warning, decrease).TrimStart();
                }
            }
        }

        Guid next = Guid.NewGuid();
        IQueryable<PublicationRow> target = publications.Query().Where(row => row.Site == site && row.Version == version);
        int changed;
        if (preserveBackup)
        {
            changed = await target.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Version, next), ct);
        }
        else
        {
            DateTimeOffset? previousUpdated = old?.Updated;
            bool keepWarning = batch?.IssueVersion is not null && old?.SyncStarted is null;
            changed = await target.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Version, next)
                .SetProperty(row => row.Previous, previous).SetProperty(row => row.PreviousUpdated, previousUpdated)
                .SetProperty(row => row.Warning, row => keepWarning && row.Warning != null ? row.Warning : warning), ct);
        }

        if (changed != 1)
        {
            throw new DbUpdateConcurrencyException("Версия отчёта изменилась.");
        }

        await RenewContentAsync(current, snapshot, originals, ct);

        if (projects is not null)
        {
            await StageCatalogAsync(site, projects, ct);
        }

        // Первая задача до полного импорта создаёт снимок без контрольной точки.
        bool firstIssue = old is null && originals is [] && batch?.IssueVersion is not null;
        if (originals is not null && !firstIssue)
        {
            if (batch!.IssueVersion is null)
            {
                await AdvanceAsync(snapshot, batch.ExpectedStart, ct);
            }

            await delta.StageAsync(site, originals, snapshot.Issues, ct);
            if (!originals.Select(issue => issue.TypeId).ToHashSet().SetEquals(snapshot.Issues.Select(issue => issue.TypeId)))
            {
                string[] keys = originals.Select(issue => issue.Key).ToArray();
                List<string?> types = await current.SelectMany(row => row.Issues)
                    .Where(row => !keys.Contains(row.Key)).Select(row => row.TypeId).Distinct().ToListAsync(ct);
                await StageIconsAsync(site, IconKind.IssueType,
                    types.Concat(snapshot.Issues.Select(issue => issue.TypeId)), ct);
            }

            return next;
        }

        await StageIconsAsync(site, IconKind.IssueType, snapshot.Issues.Select(issue => issue.TypeId), ct);
        await imports.Query().Where(row => row.Site == site).ExecuteDeleteAsync(ct);
        writer.Create(snapshot);
        return next;
    }

    /// <summary>Смена редакции исключает запоздалые ответы Jira даже при одновременном первом просмотре.</summary>
    private async Task RenewContentAsync(IQueryable<ImportRow> current, ImportRow snapshot,
        IReadOnlyList<Issue>? originals, CancellationToken ct)
    {
        foreach (IssueRow issue in snapshot.Issues.Where(row => row.Content != null))
        {
            if (string.IsNullOrWhiteSpace(issue.JiraId))
            {
                throw new InvalidDataException("Для содержимого требуется постоянный ID задачи.");
            }

            issue.ContentRevision = Guid.NewGuid();
        }

        IQueryable<IssueRow> previous = current.SelectMany(row => row.Issues);
        IQueryable<CommentRow> cache = viewed.Query().Where(row => row.Site == snapshot.Site);
        if (originals is null)
        {
            if (snapshot.Issues.Any(row => row.Content != null) || await previous.AnyAsync(row => row.ContentRevision != null, ct))
            {
                await cache.ExecuteDeleteAsync(ct);
            }

            return;
        }

        string[] keys = originals.Where(issue => issue.Content != null).Select(issue => issue.Key).ToArray();
        if (keys.Length > 0)
        {
            IQueryable<string> outdated = CommentCache.Addresses(previous.Where(row => keys.Contains(row.Key)));
            await cache.Where(row => outdated.Contains(row.IssueId)).ExecuteDeleteAsync(ct);
        }
    }

    /// <summary>Читает справочник проектов для сравнения и резервной копии.</summary>
    private Task<List<JiraProject>> ProjectsAsync(string site, CancellationToken ct)
    {
        return catalogs.Query(asNoTracking: true).Where(row => row.Site == site)
            .SelectMany(row => row.Projects).Select(row => new JiraProject(row.Id, row.Key, row.Name)).ToListAsync(ct);
    }

    /// <summary>Проверяет исходный проход, чтобы запоздалая запись не перескочила через изменения.</summary>
    private async Task AdvanceAsync(ImportRow snapshot, DateTimeOffset? expected, CancellationToken ct)
    {
        int changed = await imports.Query().Where(row => row.Site == snapshot.Site && row.SyncStarted == expected)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Updated, snapshot.Updated)
                .SetProperty(row => row.SyncStarted, snapshot.SyncStarted)
                .SetProperty(row => row.DirectoryStarted, snapshot.DirectoryStarted), ct);
        if (changed != 1)
        {
            throw new DbUpdateConcurrencyException("Исходный снимок изменился.");
        }
    }

    /// <summary>Загружает задачи со списаниями без профилей и кэша комментариев.</summary>
    public static IQueryable<IssueRow> ArchiveIssues(IQueryable<ImportRow> current)
    {
        return current.SelectMany(row => row.Issues).Include(issue => issue.Entries).AsSingleQuery();
    }

    /// <summary>Заменяет весь каталог в транзакции вызывающего сценария, включая удалённые проекты.</summary>
    private async Task StageCatalogAsync(string site, IReadOnlyList<JiraProject> projects, CancellationToken ct)
    {
        ProjectCatalogRow catalog = new()
        {
            Site = site,
            Projects = projects.Select(project => new ProjectRow
            {
                Id = project.Id,
                Key = project.Key,
                Name = project.Name
            }).ToList()
        };

        await catalogs.Query().Where(row => row.Site == site).ExecuteDeleteAsync(ct);
        catalogWriter.Create(catalog);
        await StageIconsAsync(site, IconKind.Project, projects.Select(project => project.Id), ct);
    }

    /// <summary>Сверяет только ключи одного вида иконок, не загружая картинки при импорте.</summary>
    private async Task StageIconsAsync(string site, IconKind kind, IEnumerable<string?> ids, CancellationToken ct)
    {
        string[] current = ids.OfType<string>().Where(id => id.Length > 0).Distinct().ToArray();
        IQueryable<IconRow> rows = icons.Query().Where(row => row.Kind == kind && row.Site == site);

        await rows.Where(row => !current.Contains(row.Id)).ExecuteDeleteAsync(ct);

        List<string> retained = await rows.Select(row => row.Id).ToListAsync(ct);
        List<IconRow> missing = current.Except(retained).Select(id => new IconRow
        {
            Site = site,
            Kind = kind,
            Id = id
        }).ToList();
        if (missing.Count > 0)
        {
            iconWriter.CreateRange(missing);
        }
    }

    /// <summary>Формирует граф для вставки после проверки всего ответа Jira.</summary>
    internal static IssueRow ToRow(Issue issue)
    {
        return new IssueRow
        {
            Key = issue.Key,
            JiraId = issue.JiraId,
            Content = issue.Content,
            History = issue.History,
            Summary = issue.Summary,
            Project = issue.Project,
            Type = issue.Type,
            TypeId = issue.TypeId,
            Status = issue.Status,
            StatusId = issue.StatusId,
            Priority = issue.Priority,
            PriorityColor = issue.PriorityColor,
            AssigneeId = issue.AssigneeId,
            Assignee = issue.Assignee,
            Created = issue.Created,
            Resolved = issue.Resolved,
            ByStatus = issue.ByStatus,
            StatusColor = issue.StatusColor,
            Entries = issue.Entries.Select(item => new EntryRow
            {
                Id = item.Id,
                Started = item.Started,
                Seconds = item.Seconds,
                AuthorId = item.AuthorId,
                Author = item.Author,
                Note = item.Note
            }).ToList()
        };
    }
}
