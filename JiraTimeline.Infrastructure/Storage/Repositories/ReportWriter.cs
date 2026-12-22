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
    IContextQueryRepository<ProjectCatalogRow, TimelineContext> catalogs,
    IContextCreateItemRepository<ProjectCatalogRow, TimelineContext> catalogWriter,
    IContextQueryRepository<PublicationRow, TimelineContext> publications,
    IContextQueryRepository<ScheduleRow, TimelineContext> schedules,
    IContextQueryRepository<IconRow, TimelineContext> icons,
    IContextCreateItemRepository<IconRow, TimelineContext> iconWriter) : IReportWriter
{
    /// <inheritdoc />
    public async Task StageProjectsAsync(string site, IReadOnlyList<JiraProject> projects, CancellationToken ct)
    {
        Guid version = Guid.NewGuid();
        int changed = await publications.Query().Where(row => row.Site == site)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Version, version), ct);
        if (changed != 1)
        {
            throw new InvalidOperationException("Не найдена привязка текущего сайта.");
        }

        await StageCatalogAsync(site, projects, ct);
    }

    /// <inheritdoc />
    public async Task StageReportAsync(Report report, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(report.Projects);

        ImportRow snapshot = new()
        {
            Site = report.Site,
            Updated = report.Updated ?? throw new InvalidOperationException("Отсутствует дата импорта."),
            Issues = report.Issues.Select(ToRow).ToList()
        };

        await PublishAsync(snapshot, report.Projects, false, ct);
    }

    /// <inheritdoc />
    public async Task MarkSuccessAsync(DateOnly day, DateTimeOffset completed, CancellationToken ct)
    {
        await schedules.Query().ExecuteUpdateAsync(setters => setters.SetProperty(row => row.LastSuccess, day)
            .SetProperty(row => row.CompletedAt, completed), ct);
    }

    /// <inheritdoc />
    public async Task<bool> StageRestoreAsync(string site, Guid expected, CancellationToken ct)
    {
        byte[]? previous = await publications.Query(asNoTracking: true)
            .Where(row => row.Site == site && row.Version == expected)
            .Select(row => row.Previous).SingleOrDefaultAsync(ct);
        if (previous is null)
        {
            return false;
        }

        ReportArchive archive = ReportArchive.Unpack(previous, site);
        await PublishAsync(archive.Snapshot, archive.Projects, true, ct, expected);

        return true;
    }

    /// <summary>Сохраняет предыдущую версию и заменяет обе части отчёта только для привязанного сайта.</summary>
    private async Task PublishAsync(ImportRow snapshot, IReadOnlyList<JiraProject> projects, bool restore, CancellationToken ct, Guid? expected = null)
    {
        string site = snapshot.Site;
        Guid version = expected ?? await publications.Query(asNoTracking: true)
            .Where(row => row.Site == site).Select(row => row.Version).SingleAsync(ct);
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
