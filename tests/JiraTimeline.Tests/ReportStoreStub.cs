using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Application.Publishing;

namespace JiraTimeline.Tests;

/// <summary>Фиксирует публикацию пользователей вместе с отчётом.</summary>
internal sealed class ReportStoreStub : IReportStore, IReportPublisher
{
    public Report? Saved { get; set; }
    public ImportBatch? Batch { get; set; }

    /// <inheritdoc />
    public Task<SyncCheckpoint?> CheckpointAsync(string site, CancellationToken ct)
    {
        return Task.FromResult(Batch?.Checkpoint);
    }

    /// <inheritdoc />
    public Task<List<Issue>> AffectedAsync(string site, JiraChanges changes, CancellationToken ct)
    {
        return Task.FromResult(Saved?.Issues.ToList() ?? []);
    }

    /// <inheritdoc />
    public Task<Issue?> IssueAsync(string site, string key, CancellationToken ct, string? jiraId = null)
    {
        if (Saved?.Site != site)
        {
            return Task.FromResult<Issue?>(null);
        }

        return Task.FromResult(Saved.Issues.SingleOrDefault(issue =>
            jiraId == null || issue.JiraId == null ? issue.Key == key : issue.JiraId == jiraId));
    }

    public IReadOnlyCollection<JiraUser> Users { get; private set; } = [];
    public bool Reject { get; init; }
    public bool Restored { get; private set; }
    public List<ReportWindow?> Reads { get; } = [];
    public Func<ReportWindow, Report>? ReadPage { get; set; }
    public List<(string Kind, string Search, int Offset)> Searches { get; } = [];

    /// <inheritdoc />
    public Task<Guid> VersionAsync(string site, CancellationToken ct)
    {
        return Task.FromResult(Saved?.Version ?? Guid.Empty);
    }

    /// <inheritdoc />
    public Task<bool> RestoreAsync(string site, Guid expected, CancellationToken ct)
    {
        Restored = Saved?.Version == expected;
        return Task.FromResult(Restored);
    }

    /// <inheritdoc />
    public Task<CatalogPage> CatalogAsync(string site, string kind, string search, int offset, CancellationToken ct)
    {
        Searches.Add((kind, search, offset));
        return Task.FromResult(new CatalogPage(0, []));
    }

    /// <inheritdoc />
    public Task<Report> LoadAsync(string site, CancellationToken ct, ReportWindow? window = null)
    {
        Reads.Add(window);
        if (window is not null && ReadPage is not null)
        {
            return Task.FromResult(ReadPage(window));
        }

        return Task.FromResult(Saved ?? new Report(site, null, [], null));
    }

    /// <inheritdoc />
    public Task SaveProjectsAsync(string site, IReadOnlyList<JiraProject> projects, CancellationToken ct)
    {
        Report previous = Saved ?? new Report(site, null, [], null);
        Saved = previous with { Projects = projects };
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task PublishAsync(ImportBatch batch, CancellationToken ct)
    {
        if (Reject)
        {
            throw new IOException();
        }

        Batch = batch;
        Saved = batch.Report;
        Users = batch.Users;
        return Task.CompletedTask;
    }
}
