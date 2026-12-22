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
    IContextQueryRepository<AvatarRow, TimelineContext> avatars,
    IContextCreateItemRepository<AvatarRow, TimelineContext> avatarWriter,
    IUnitOfWorkContext<TimelineContext> unit) : IReportStore
{
    /// <summary>Отбирает в SQL только поля основного отчёта, без приватного текста и изображений.</summary>
    public static Expression<Func<ImportRow, Report>> Summary => row => new Report(
        row.Site, row.Updated,
        row.Issues.Select(issue => new Issue(
            issue.Key, issue.Summary, issue.Project, issue.Type, issue.Status, issue.Priority,
            issue.AssigneeId, issue.Assignee, issue.Created, issue.Resolved, issue.ByStatus,
            issue.Entries.Select(entry => new TimeEntry(entry.Id, entry.Started, entry.Seconds,
                entry.AuthorId, entry.Author, null, null)).ToList(), issue.StatusColor, issue.PriorityColor)).ToList(), null);

    /// <inheritdoc />
    public async Task<Report> LoadAsync(string site, CancellationToken ct)
    {
        // Оба запроса видят одну версию данных, даже если одновременно завершается импорт.
        await using IDbContextTransaction transaction = await unit.Database
            .BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);

        ProjectCatalogRow? catalog = await catalogs.Query(asNoTracking: true)
            .Where(row => row.Site == site)
            .Include(row => row.Projects)
            .SingleOrDefaultAsync(ct);
        // Не читаем тексты списаний и изображения при открытии отчёта.
        Report? snapshot = await imports.Query(asNoTracking: true)
            .Where(row => row.Site == site)
            .Select(Summary)
            .AsSingleQuery()
            .SingleOrDefaultAsync(ct);
        await transaction.CommitAsync(ct);

        List<JiraProject>? projects = catalog?.Projects
            .Select(project => new JiraProject(project.Id, project.Key, project.Name)).ToList();
        return new Report(site, snapshot?.Updated, snapshot?.Issues ?? [], projects);
    }

    /// <inheritdoc />
    public async Task SaveProjectsAsync(string site, IReadOnlyList<JiraProject> projects, CancellationToken ct)
    {
        await using IDbContextTransaction transaction = await unit.Database.BeginTransactionAsync(ct);

        await StageCatalogAsync(site, projects, ct);
        await unit.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <inheritdoc />
    public async Task ReplaceAsync(Report report, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(report.Projects);
        ImportRow snapshot = new()
        {
            Site = report.Site,
            Updated = report.Updated ?? throw new InvalidOperationException("Отсутствует дата импорта."),
            Issues = report.Issues.Select(ToRow).ToList()
        };

        await using IDbContextTransaction transaction = await unit.Database.BeginTransactionAsync(ct);

        await StageCatalogAsync(report.Site, report.Projects, ct);
        await StageAuthorsAsync(report, ct);
        await imports.Query().ExecuteDeleteAsync(ct);
        writer.Create(snapshot);
        await unit.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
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

        await catalogs.Query().ExecuteDeleteAsync(ct);
        catalogWriter.Create(catalog);
    }

    /// <summary>Сохраняет кэш неизменённых аватаров между полными заменами отчёта.</summary>
    private async Task StageAuthorsAsync(Report report, CancellationToken ct)
    {
        Dictionary<string, string> urls = report.Issues.SelectMany(issue => issue.Entries)
            .Where(item => !string.IsNullOrWhiteSpace(item.AvatarUrl))
            .GroupBy(item => item.AuthorId)
            .ToDictionary(group => group.Key, group => group.MaxBy(item => item.Started)!.AvatarUrl!);
        var existing = await avatars.Query(asNoTracking: true)
            .Select(row => new { row.Site, row.Id, row.Url }).ToListAsync(ct);
        List<string> removed = [];
        foreach (var item in existing)
        {
            if (item.Site == report.Site && urls.GetValueOrDefault(item.Id) == item.Url)
            {
                urls.Remove(item.Id);
            }
            else
            {
                removed.Add(item.Id);
            }
        }

        if (removed.Count > 0)
        {
            await avatars.Query().Where(row => removed.Contains(row.Id)).ExecuteDeleteAsync(ct);
        }

        avatarWriter.CreateRange(urls.Select(pair => new AvatarRow
        {
            Id = pair.Key,
            Site = report.Site,
            Url = pair.Value
        }).ToList());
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
