using System.Security.Claims;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Восстанавливает выборку администратора из одной публикации без запуска синхронизации.</summary>
public class ExportSelection(IReportStore store, IJiraSource source)
{
    /// <summary>Читает все страницы периода и сохраняет порядок задач на экране.</summary>
    public async Task<ServiceResult<Report>> ReadAsync(ClaimsPrincipal user, ExportQuery? query, CancellationToken ct)
    {
        if (!Dashboard.IsAdmin(user))
        {
            return ServiceResult<Report>.Fail(ServiceError.Unauthorized);
        }

        if (query is null || query.Version == Guid.Empty || query.Start >= query.End ||
            query.Keys is not { Length: > 0 } || query.Keys.Any(string.IsNullOrWhiteSpace) ||
            query.Entries < 0 || query.Seconds < 0 || query.Filters?.Length > 32767)
        {
            return ServiceResult<Report>.Fail(ServiceError.InvalidExport);
        }

        ReportWindow window = new(query.Start.ToUniversalTime(), query.End.ToUniversalTime(), query.Done, 0,
            query.Version, query.Created, query.All);
        if (window.HasConflictingModes)
        {
            return ServiceResult<Report>.Fail(ServiceError.InvalidExport);
        }

        HashSet<string> authors = new(query.Authors ?? [], StringComparer.Ordinal);
        if (query.Authors is not null && (query.Author is not null || authors.Count == 0 ||
            authors.Count != query.Authors.Length || authors.Any(string.IsNullOrWhiteSpace)))
        {
            return ServiceResult<Report>.Fail(ServiceError.InvalidExport);
        }

        if (!string.IsNullOrEmpty(query.Author))
        {
            authors.Add(query.Author);
        }

        HashSet<string> missing = new(query.Keys, StringComparer.Ordinal);
        if (missing.Count != query.Keys.Length)
        {
            return ServiceResult<Report>.Fail(ServiceError.InvalidExport);
        }

        Dictionary<string, Issue> found = new(StringComparer.Ordinal);
        bool byIssue = query.Done || query.Created;
        Report? first = null;
        long seconds = 0;
        long entries = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            Report page = await store.LoadAsync(source.Site, ct, window);
            if (page.Version != query.Version)
            {
                return ServiceResult<Report>.Fail(ServiceError.StaleReport);
            }

            first ??= page;
            foreach (Issue issue in page.Issues)
            {
                if (!missing.Remove(issue.Key))
                {
                    continue;
                }

                if (query.Created && !window.Contains(issue.Created) || query.Done && !window.Contains(issue.Resolved))
                {
                    return ServiceResult<Report>.Fail(ServiceError.InvalidExport);
                }

                List<TimeEntry> logs = issue.Entries.Where(entry =>
                    (authors.Count == 0 || authors.Contains(entry.AuthorId)) &&
                    (byIssue || window.Contains(entry.Started))).ToList();
                bool allowEmpty = byIssue || query.All && (window.Contains(issue.Created) || window.Contains(issue.Resolved));
                if (logs.Count == 0 && (!allowEmpty || authors.Count != 0))
                {
                    return ServiceResult<Report>.Fail(ServiceError.InvalidExport);
                }

                found.Add(issue.Key, issue with { Entries = logs });
                entries += logs.Count;
                seconds += logs.Sum(entry => (long)entry.Seconds);
            }

            if (missing.Count == 0 || !page.More || page.Issues.Count == 0)
            {
                break;
            }

            window = window with { Offset = window.Offset + page.Issues.Count };
        }

        if (missing.Count > 0 || entries != query.Entries || seconds != query.Seconds)
        {
            return ServiceResult<Report>.Fail(ServiceError.StaleReport);
        }

        if (query.ProjectKeys is not null)
        {
            HashSet<string> projects = found.Values.Select(issue => issue.Project).ToHashSet();
            if (projects.Count != query.ProjectKeys.Length || !projects.SetEquals(query.ProjectKeys))
            {
                return ServiceResult<Report>.Fail(ServiceError.InvalidExport);
            }
        }

        return ServiceResult<Report>.Success(first with
        {
            Issues = query.Keys.Select(key => found[key]).ToList(),
            More = false
        });
    }
}
