using System.Linq.Expressions;
using EFCoreLibrary.Abstractions.Database.Repository.Base;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Domain;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Читает согласованный снимок отчёта, версии и справочников.</summary>
public class ReportStore(
    IContextQueryRepository<ImportRow, TimelineContext> imports,
    IContextGetItemByPredicateRepository<ProjectCatalogRow, TimelineContext> catalogs,
    IContextQueryRepository<PublicationRow, TimelineContext> publications,
    CatalogReader directory) : IReportQueries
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
    internal static Expression<Func<ImportRow, Report>> Summary(ReportWindow? window)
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
    public Task<Publication> PublicationAsync(string site, CancellationToken ct)
    {
        return publications.Query(asNoTracking: true)
            .Where(row => row.Site == site)
            .Select(row => new Publication(row.Version, row.PreviousUpdated, row.Warning)).SingleAsync(ct);
    }

    /// <inheritdoc />
    public async Task<List<JiraProject>?> ProjectsAsync(string site, CancellationToken ct)
    {
        ProjectCatalogRow? catalog = await catalogs.GetItemByPredicateAsync(row => row.Site == site,
            asNoTracking: true, include: query => query.Include(row => row.Projects), ct: ct);

        return catalog?.Projects.Select(project => new JiraProject(project.Id, project.Key, project.Name)).ToList();
    }

    /// <inheritdoc />
    public Task<ReportIndex> IndexAsync(string site, CancellationToken ct)
    {
        return directory.IndexAsync(site, ct);
    }

    /// <inheritdoc />
    public Task<Report?> PageAsync(string site, ReportWindow? window, CancellationToken ct)
    {
        return imports.Query(asNoTracking: true).Where(row => row.Site == site)
            .Select(Summary(window)).AsSingleQuery().SingleOrDefaultAsync(ct);
    }

    /// <inheritdoc />
    public Task<Guid> VersionAsync(string site, CancellationToken ct)
    {
        return publications.Query(asNoTracking: true).Where(row => row.Site == site)
            .Select(row => row.Version).SingleAsync(ct);
    }
}
