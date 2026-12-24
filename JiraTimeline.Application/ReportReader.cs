using JiraTimeline.Application.Models;
using JiraTimeline.Application.Publishing;
using JiraTimeline.Domain;

namespace JiraTimeline.Application;

/// <summary>Собирает страницу, справочники и версию отчёта из одного снимка.</summary>
public class ReportReader(IReportQueries queries, IUnitOfWorkScope unit) : IReportStore
{
    /// <inheritdoc />
    public async Task<Report> LoadAsync(string site, CancellationToken ct, ReportWindow? window = null)
    {
        await using ITransaction transaction = await unit.BeginSnapshotAsync(ct);

        Publication state = await queries.PublicationAsync(site, ct);
        List<JiraProject>? projects = null;
        ReportIndex? index = null;
        if (window is null || window.Offset == 0)
        {
            projects = await queries.ProjectsAsync(site, ct);
            if (window?.Version != state.Version)
            {
                index = await queries.IndexAsync(site, ct);
            }
        }

        Report? snapshot = await queries.PageAsync(site, window, ct);
        await transaction.CommitAsync(ct);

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
    public Task<SyncCheckpoint?> CheckpointAsync(string site, CancellationToken ct)
    {
        return queries.CheckpointAsync(site, ct);
    }

    /// <inheritdoc />
    public Task<List<Issue>> AffectedAsync(string site, JiraChanges changes, CancellationToken ct)
    {
        return queries.AffectedAsync(site, changes, ct);
    }

    /// <inheritdoc />
    public Task<Issue?> IssueAsync(string site, string key, CancellationToken ct, string? jiraId = null)
    {
        return queries.IssueAsync(site, key, ct, jiraId);
    }

    /// <inheritdoc />
    public Task<CatalogPage> CatalogAsync(string site, string kind, string search, int offset, CancellationToken ct)
    {
        return queries.CatalogAsync(site, kind, search, offset, ct);
    }

    /// <inheritdoc />
    public Task<Guid> VersionAsync(string site, CancellationToken ct)
    {
        return queries.VersionAsync(site, ct);
    }
}
