using EFCoreLibrary.Abstractions.Database.Repository.Base;
using JiraTimeline.Application.Models;
using JiraTimeline.Application.Publishing;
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
    public Task<PublicationState> StateAsync(string site, CancellationToken ct)
    {
        IQueryable<ImportRow> current = imports.Query(asNoTracking: true);

        return publications.Query(asNoTracking: true).Where(row => row.Site == site)
            .LeftJoin(current, row => row.Site, row => row.Site,
                (publication, snapshot) => new PublicationState(publication.Version, publication.Warning,
                    publication.Previous != null, (DateTimeOffset?)snapshot!.Updated, snapshot.SyncStarted,
                    snapshot.Issues.Count, snapshot.Issues.SelectMany(issue => issue.Entries).Count()))
            .SingleAsync(ct);
    }

    /// <inheritdoc />
    public async Task AdvanceAsync(ImportBatch batch, Guid? version, CancellationToken ct)
    {
        if (version is Guid next)
        {
            int changed = await publications.Query().Where(row => row.Site == batch.Report.Site)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Version, next), ct);
            if (changed != 1)
            {
                throw new DbUpdateConcurrencyException("Не найдена привязка текущего сайта.");
            }
        }

        await AdvanceAsync(batch, ct);
    }

    /// <inheritdoc />
    public Task<Guid> StageReportAsync(ImportBatch batch, PublicationChange change, CancellationToken ct)
    {
        Report report = batch.Report;
        ImportRow snapshot = new()
        {
            Site = report.Site,
            SyncStarted = batch.Checkpoint?.Started,
            FullStarted = batch.Checkpoint?.Full,
            DirectoryStarted = batch.Checkpoint?.Directory,
            Updated = report.Updated!.Value,
            Issues = report.Issues.Select(ToRow).ToList()
        };

        return PublishAsync(snapshot, report.Projects, change, ct, batch);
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
        DateTimeOffset? updated = await imports.Query(asNoTracking: true).Where(row => row.Site == site)
            .Select(row => (DateTimeOffset?)row.Updated).SingleOrDefaultAsync(ct);
        PublicationChange change = new(expected, updated, null, PreserveBackup: false, ReplaceAll: true);

        return await PublishAsync(archive.Snapshot, archive.Projects, change, ct);
    }

    /// <summary>Применяет изменение к ожидаемой версии и сохраняет архив в той же транзакции.</summary>
    private async Task<Guid> PublishAsync(ImportRow snapshot, IReadOnlyList<JiraProject>? projects,
        PublicationChange change, CancellationToken ct, ImportBatch? batch = null)
    {
        string site = snapshot.Site;
        IQueryable<ImportRow> current = imports.Query(asNoTracking: true).Where(row => row.Site == site);
        IReadOnlyList<Issue>? originals = batch?.Originals;
        Guid next = Guid.NewGuid();
        IQueryable<PublicationRow> target = publications.Query()
            .Where(row => row.Site == site && row.Version == change.Expected);

        int changed;
        if (change.PreserveBackup)
        {
            changed = await target.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Version, next), ct);
        }
        else
        {
            byte[]? previous = null;
            if (change.PreviousUpdated is DateTimeOffset updated)
            {
                List<JiraProject> catalog = await ProjectsAsync(site, ct);
                IAsyncEnumerable<IssueRow> stream = ArchiveIssues(current).AsAsyncEnumerable();
                previous = await ReportArchive.PackAsync(site, updated, stream, catalog, ct);
            }

            changed = await target.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Version, next)
                .SetProperty(row => row.Previous, previous).SetProperty(row => row.PreviousUpdated, change.PreviousUpdated)
                .SetProperty(row => row.Warning, change.Warning), ct);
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

        if (originals is not null && !change.ReplaceAll)
        {
            if (batch!.Checkpoint is not null)
            {
                await AdvanceAsync(batch, ct);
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
    public Task<List<JiraProject>> ProjectsAsync(string site, CancellationToken ct)
    {
        return catalogs.Query(asNoTracking: true).Where(row => row.Site == site)
            .SelectMany(row => row.Projects).Select(row => new JiraProject(row.Id, row.Key, row.Name)).ToListAsync(ct);
    }

    /// <summary>Проверяет исходный проход, чтобы запоздалая запись не перескочила через изменения.</summary>
    private async Task AdvanceAsync(ImportBatch batch, CancellationToken ct)
    {
        Report report = batch.Report;
        SyncCheckpoint checkpoint = batch.Checkpoint!;

        int changed = await imports.Query().Where(row => row.Site == report.Site && row.SyncStarted == batch.ExpectedStart)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Updated, report.Updated!.Value)
                .SetProperty(row => row.SyncStarted, checkpoint.Started)
                .SetProperty(row => row.DirectoryStarted, checkpoint.Directory), ct);
        if (changed != 1)
        {
            throw new DbUpdateConcurrencyException("Исходный снимок изменился.");
        }
    }

    /// <summary>Загружает задачи со списаниями без профилей и кэша комментариев.</summary>
    internal static IQueryable<IssueRow> ArchiveIssues(IQueryable<ImportRow> current)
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
