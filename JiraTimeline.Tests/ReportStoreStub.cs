using JiraTimeline.Application;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Tests;

/// <summary>Фиксирует публикацию пользователей вместе с отчётом.</summary>
internal sealed class ReportStoreStub : IReportStore
{
    public Report? Saved { get; set; }
    public IReadOnlyCollection<JiraUser> Users { get; private set; } = [];
    public bool Reject { get; init; }

    /// <inheritdoc />
    public Task<Report> LoadAsync(string site, CancellationToken ct)
    {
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
    public Task ReplaceAsync(Report report, IReadOnlyCollection<JiraUser> users, CancellationToken ct)
    {
        if (Reject)
        {
            throw new IOException();
        }

        Saved = report;
        Users = users;
        return Task.CompletedTask;
    }
}
