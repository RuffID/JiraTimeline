using System.Data;
using System.Linq.Expressions;
using EFCoreLibrary.Abstractions.Database;
using EFCoreLibrary.Abstractions.Database.Repository.Base;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Domain;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Читает согласованный снимок отчёта, версии и справочников.</summary>
public class ReportStore(
    IContextQueryRepository<ImportRow, TimelineContext> imports,
    IContextQueryRepository<ProjectCatalogRow, TimelineContext> catalogs,
    IContextQueryRepository<PublicationRow, TimelineContext> publications,
    CatalogReader directory,
    IUnitOfWorkContext<TimelineContext> unit) : IReportStore
{
    /// <inheritdoc />
    public Task<SyncCheckpoint?> CheckpointAsync(string site, CancellationToken ct)
    {
        return imports.Query(asNoTracking: true)
            .Where(row => row.Site == site && row.SyncStarted != null && row.FullStarted != null && row.DirectoryStarted != null)
            .Select(row => new SyncCheckpoint(row.SyncStarted!.Value, row.FullStarted!.Value, row.DirectoryStarted!.Value))
            .SingleOrDefaultAsync(ct);
    }

    /// <inheritdoc />
    public async Task<List<Issue>> AffectedAsync(string site, JiraChanges changes, CancellationToken ct)
    {
        string[] ids = changes.Issues.Select(issue => issue.JiraId!)
            .Concat(changes.Worklogs.Keys).Distinct().ToArray();
        string[] logs = changes.Worklogs.Values.SelectMany(items => items).Select(entry => entry.Id)
            .Concat(changes.Deleted).ToArray();
        if (ids.Length == 0 && logs.Length == 0)
        {
            return [];
        }

        IQueryable<IssueRow> affected = imports.Query(asNoTracking: true).Where(row => row.Site == site)
            .SelectMany(row => row.Issues)
            .Where(issue => ids.Contains(issue.JiraId!) || issue.Entries.Any(entry => logs.Contains(entry.Id)));

        return await ForMerge(affected).ToListAsync(ct);
    }

    /// <inheritdoc />
    public Task<Issue?> IssueAsync(string site, string key, CancellationToken ct, string? jiraId = null)
    {
        IQueryable<IssueRow> selected = imports.Query(asNoTracking: true).Where(row => row.Site == site)
            .SelectMany(row => row.Issues)
            .Where(issue => jiraId == null || issue.JiraId == null ? issue.Key == key : issue.JiraId == jiraId);

        return ForMerge(selected).SingleOrDefaultAsync(ct);
    }

    /// <summary>Читает приватные поля только для внутреннего сравнения, без кэша просмотров и профилей.</summary>
    private static IQueryable<Issue> ForMerge(IQueryable<IssueRow> issues)
    {
        return issues.Select(issue => new Issue(issue.Key, issue.Summary, issue.Project, issue.Type, issue.Status, issue.Priority,
            issue.AssigneeId, issue.Assignee, issue.Created, issue.Resolved, issue.ByStatus,
            issue.Entries.Select(entry => new TimeEntry(entry.Id, entry.Started, entry.Seconds,
                entry.AuthorId, entry.Author, null, null, null) { Note = entry.Note }).ToList(),
            issue.StatusColor, issue.PriorityColor, issue.TypeId, null, null, issue.StatusId)
            { JiraId = issue.JiraId, History = issue.History, Content = issue.Content });
    }

    /// <summary>Применяет период и ограничение размера страницы в БД до загрузки графа.</summary>
    public static Expression<Func<ImportRow, Report>> Summary(ReportWindow? window)
    {
        DateTimeOffset start = window?.Start ?? DateTimeOffset.MinValue;
        DateTimeOffset end = window?.End ?? DateTimeOffset.MaxValue;
        bool unbounded = window is null;
        bool done = window is { Done: true } or { All: true };
        bool created = window is { Created: true } or { All: true };
        bool work = window is { Done: false, Created: false };
        int offset = window?.Offset ?? 0;

        return row => new Report(row.Site, row.Updated,
            row.Issues.Where(issue => unbounded
                    || done && issue.Resolved >= start && issue.Resolved < end
                    || created && issue.Created >= start && issue.Created < end
                    || work && issue.Entries.Any(entry => entry.Started >= start && entry.Started < end))
                .OrderBy(issue => issue.Key).Skip(offset).Take(ReportWindow.PAGE_SIZE + 1)
                .Select(issue => new Issue(
                    issue.Key, issue.Summary, issue.Project, issue.Type, issue.Status, issue.Priority,
                    issue.AssigneeId, issue.Assignee, issue.Created, issue.Resolved, issue.ByStatus,
                    issue.Entries.Select(entry => new TimeEntry(entry.Id, entry.Started, entry.Seconds,
                        entry.AuthorId, entry.Author, null, null)).ToList(), issue.StatusColor, issue.PriorityColor,
                    issue.TypeId, null, null, issue.StatusId)
                    { JiraId = issue.JiraId, History = issue.History, ContentRevision = issue.ContentRevision }).ToList(), null);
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
    public Task<Guid> VersionAsync(string site, CancellationToken ct)
    {
        return publications.Query(asNoTracking: true).Where(row => row.Site == site)
            .Select(row => row.Version).SingleAsync(ct);
    }
}
