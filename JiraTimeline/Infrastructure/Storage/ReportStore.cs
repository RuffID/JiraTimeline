using System.Data;
using System.Linq.Expressions;
using EFCoreLibrary.Abstractions.Database;
using EFCoreLibrary.Abstractions.Database.Repository.Base;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Сохраняет весь граф импорта через общий контекст EFCoreLibrary.</summary>
public class ReportStore(
    IContextQueryRepository<ImportRow, TimelineContext> imports,
    IContextCreateItemRepository<ImportRow, TimelineContext> writer,
    IContextQueryRepository<ProjectCatalogRow, TimelineContext> catalogs,
    IContextCreateItemRepository<ProjectCatalogRow, TimelineContext> catalogWriter,
    IContextQueryRepository<PublicationRow, TimelineContext> publications,
    IContextQueryRepository<ScheduleRow, TimelineContext> schedules,
    ProfileWriter profiles,
    CatalogReader directory,
    TimeProvider clock,
    IContextQueryRepository<IconRow, TimelineContext> icons,
    IContextCreateItemRepository<IconRow, TimelineContext> iconWriter,
    IUnitOfWorkContext<TimelineContext> unit) : IReportStore, IUserStore
{
    // В одном процессе импорт и параллельные открытия обсуждений могут впервые увидеть один accountId.
    private static readonly SemaphoreSlim UserWrites = new(1, 1);

    /// <summary>Применяет период и ограничение размера страницы в БД до загрузки графа.</summary>
    public static Expression<Func<ImportRow, Report>> Summary(ReportWindow? window)
    {
        DateTimeOffset start = window?.Start ?? DateTimeOffset.MinValue;
        DateTimeOffset end = window?.End ?? DateTimeOffset.MaxValue;
        bool done = window?.Done ?? true;
        int offset = window?.Offset ?? 0;
        return row => new Report(row.Site, row.Updated,
            row.Issues.Where(issue => done
                    ? issue.Resolved >= start && issue.Resolved < end
                    : issue.Entries.Any(entry => entry.Started >= start && entry.Started < end))
                .OrderBy(issue => issue.Key).Skip(offset).Take(ReportWindow.PAGE_SIZE + 1)
                .Select(issue => new Issue(
                    issue.Key, issue.Summary, issue.Project, issue.Type, issue.Status, issue.Priority,
                    issue.AssigneeId, issue.Assignee, issue.Created, issue.Resolved, issue.ByStatus,
                    issue.Entries.Select(entry => new TimeEntry(entry.Id, entry.Started, entry.Seconds,
                        entry.AuthorId, entry.Author, null, null)).ToList(), issue.StatusColor, issue.PriorityColor,
                    issue.TypeId, null)).ToList(), null);
    }

    /// <inheritdoc />
    public Task<CatalogPage> CatalogAsync(string site, string kind, string search, int offset, CancellationToken ct)
    {
        return directory.PageAsync(site, kind, search, offset, ct);
    }

    /// <inheritdoc />
    public async Task<Report> LoadAsync(string site, CancellationToken ct, ReportWindow? window = null)
    {
        // Оба запроса видят одну версию данных, даже если одновременно завершается импорт.
        await using IDbContextTransaction transaction = await unit.Database
            .BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);

        Publication state = await publications.Query(asNoTracking: true)
            .Where(row => row.Site == site)
            .Select(row => new Publication(row.Version, row.PreviousUpdated, row.Warning)).SingleAsync(ct);
        ProjectCatalogRow? catalog = null;
        ReportIndex? index = null;
        if (window is null || window.Offset == 0)
        {
            catalog = await catalogs.Query(asNoTracking: true).Where(row => row.Site == site)
                .Include(row => row.Projects).SingleOrDefaultAsync(ct);
            if (window?.Version != state.Version)
            {
                index = await directory.IndexAsync(site, ct);
            }
        }

        // Не читаем тексты списаний и изображения при открытии отчёта.
        Report? snapshot = await imports.Query(asNoTracking: true)
            .Where(row => row.Site == site)
            .Select(Summary(window))
            .AsSingleQuery()
            .SingleOrDefaultAsync(ct);
        await transaction.CommitAsync(ct);

        List<JiraProject>? projects = catalog?.Projects
            .Select(project => new JiraProject(project.Id, project.Key, project.Name)).ToList();
        IReadOnlyList<Issue> tasks = snapshot?.Issues ?? [];
        return new Report(site, snapshot?.Updated, tasks.Take(ReportWindow.PAGE_SIZE).ToList(), projects)
        {
            Version = state.Version,
            More = tasks.Count > ReportWindow.PAGE_SIZE,
            Index = index,
            Warning = state.Warning,
            PreviousUpdated = state.PreviousUpdated
        };
    }

    /// <inheritdoc />
    public async Task SaveProjectsAsync(string site, IReadOnlyList<JiraProject> projects, CancellationToken ct)
    {
        await using IDbContextTransaction transaction = await unit.Database.BeginTransactionAsync(ct);

        Guid version = Guid.NewGuid();
        int changed = await publications.Query().Where(row => row.Site == site)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Version, version), ct);
        if (changed != 1)
        {
            throw new InvalidOperationException("Не найдена привязка текущего сайта.");
        }

        await StageCatalogAsync(site, projects, ct);
        await unit.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <inheritdoc />
    public Task ReplaceAsync(Report report, IReadOnlyCollection<JiraUser> users, CancellationToken ct)
    {
        return SaveAsync(report.Site, users, report, ct);
    }

    /// <inheritdoc />
    public Task SaveAuthorsAsync(string site, IReadOnlyCollection<JiraUser> authors, CancellationToken ct)
    {
        return SaveAsync(site, authors, null, ct);
    }

    /// <summary>Сериализует запись справочника до фиксации общей транзакции с отчётом.</summary>
    private async Task SaveAsync(string site, IReadOnlyCollection<JiraUser> users, Report? report, CancellationToken ct)
    {
        await using IDbContextTransaction transaction = await unit.Database.BeginTransactionAsync(ct);
        if (report is not null)
        {
            ArgumentNullException.ThrowIfNull(report.Projects);
            ImportRow snapshot = new()
            {
                Site = report.Site,
                Updated = report.Updated ?? throw new InvalidOperationException("Отсутствует дата импорта."),
                Issues = report.Issues.Select(ToRow).ToList()
            };

            await PublishAsync(snapshot, report.Projects, false, ct);
            if (report.ScheduledFor is DateOnly day)
            {
                DateTimeOffset completed = clock.GetUtcNow();
                await schedules.Query().ExecuteUpdateAsync(setters => setters.SetProperty(row => row.LastSuccess, day)
                    .SetProperty(row => row.CompletedAt, completed), ct);
            }

            // Сохраняем граф в незавершённой транзакции до блокировки записи профилей.
            await unit.SaveChangesAsync(ct);
        }

        await UserWrites.WaitAsync(ct);
        try
        {
            await profiles.StageAsync(site, users, report is not null, ct);

            await unit.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        finally
        {
            UserWrites.Release();
        }
    }

    /// <inheritdoc />
    public Task<Guid> VersionAsync(string site, CancellationToken ct)
    {
        return publications.Query(asNoTracking: true).Where(row => row.Site == site)
            .Select(row => row.Version).SingleAsync(ct);
    }

    /// <inheritdoc />
    public async Task<bool> RestoreAsync(string site, Guid expected, CancellationToken ct)
    {
        await using IDbContextTransaction transaction = await unit.Database.BeginTransactionAsync(ct);
        byte[]? previous = await publications.Query(asNoTracking: true)
            .Where(row => row.Site == site && row.Version == expected)
            .Select(row => row.Previous).SingleOrDefaultAsync(ct);
        if (previous is null)
        {
            return false;
        }

        ReportArchive archive = ReportArchive.Unpack(previous, site);
        await PublishAsync(archive.Snapshot, archive.Projects, true, ct, expected);
        await unit.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    /// <summary>Сохраняет предыдущую версию и заменяет обе части отчёта только для привязанного сайта.</summary>
    private async Task PublishAsync(ImportRow snapshot, IReadOnlyList<JiraProject> projects, bool restore, CancellationToken ct, Guid? expected = null)
    {
        string site = snapshot.Site;
        Guid version = expected ?? await VersionAsync(site, ct);
        IQueryable<ImportRow> current = imports.Query(asNoTracking: true).Where(row => row.Site == site);
        var old = await current.Select(row => new
        {
            row.Updated,
            Tasks = row.Issues.Count,
            Logs = row.Issues.SelectMany(issue => issue.Entries).Count()
        }).SingleOrDefaultAsync(ct);

        byte[]? previous = null;
        string? warning = null;
        if (old is not null)
        {
            List<JiraProject> catalog = await catalogs.Query(asNoTracking: true).Where(row => row.Site == site)
                .SelectMany(row => row.Projects).Select(row => new JiraProject(row.Id, row.Key, row.Name)).ToListAsync(ct);
            IAsyncEnumerable<IssueRow> stream = ArchiveIssues(current).AsAsyncEnumerable();
            previous = await ReportArchive.PackAsync(site, old.Updated, stream, catalog, ct);
            if (!restore)
            {
                warning = Publication.Compare(old.Tasks, old.Logs,
                    snapshot.Issues.Count, snapshot.Issues.Sum(issue => issue.Entries.Count));
            }
        }

        DateTimeOffset? previousUpdated = old?.Updated;
        Guid next = Guid.NewGuid();
        int changed = await publications.Query().Where(row => row.Site == site && row.Version == version)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Version, next)
                .SetProperty(row => row.Previous, previous).SetProperty(row => row.PreviousUpdated, previousUpdated)
                .SetProperty(row => row.Warning, warning), ct);
        if (changed != 1)
        {
            throw new DbUpdateConcurrencyException("Версия отчёта изменилась.");
        }

        await StageCatalogAsync(site, projects, ct);
        await StageIconsAsync(site, IconKind.IssueType, snapshot.Issues.Select(issue => issue.TypeId), ct);
        await imports.Query().Where(row => row.Site == site).ExecuteDeleteAsync(ct);
        writer.Create(snapshot);
    }

    /// <summary>Включает тексты списаний только для внутренней копии без загрузки профилей.</summary>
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
    private static IssueRow ToRow(Issue issue)
    {
        return new IssueRow
        {
            Key = issue.Key,
            Summary = issue.Summary,
            Project = issue.Project,
            Type = issue.Type,
            TypeId = issue.TypeId,
            Status = issue.Status,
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
                Comment = item.Comment
            }).ToList()
        };
    }
}
