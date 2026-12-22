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
    IContextQueryRepository<IconRow, TimelineContext> icons,
    IContextCreateItemRepository<IconRow, TimelineContext> iconWriter,
    IUnitOfWorkContext<TimelineContext> unit) : IReportStore, IUserStore
{
    // В одном процессе импорт и параллельные открытия обсуждений могут впервые увидеть один accountId.
    private static readonly SemaphoreSlim UserWrites = new(1, 1);

    /// <summary>Отбирает в SQL только поля основного отчёта, без приватного текста и изображений.</summary>
    public static Expression<Func<ImportRow, Report>> Summary => row => new Report(
        row.Site, row.Updated,
        row.Issues.Select(issue => new Issue(
            issue.Key, issue.Summary, issue.Project, issue.Type, issue.Status, issue.Priority,
            issue.AssigneeId, issue.Assignee, issue.Created, issue.Resolved, issue.ByStatus,
            issue.Entries.Select(entry => new TimeEntry(entry.Id, entry.Started, entry.Seconds,
                entry.AuthorId, entry.Author, null, null)).ToList(), issue.StatusColor, issue.PriorityColor,
            issue.TypeId, null)).ToList(), null);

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
        await UserWrites.WaitAsync(ct);
        try
        {
            await using IDbContextTransaction transaction = await unit.Database.BeginTransactionAsync(ct);
            await StageUsersAsync(site, users, report is not null, ct);
            if (report is not null)
            {
                await StageReportAsync(report, ct);
            }

            await unit.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        finally
        {
            UserWrites.Release();
        }
    }

    /// <summary>Заменяет отчёт только при полной синхронизации, в одной транзакции с пользователями.</summary>
    private async Task StageReportAsync(Report report, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(report.Projects);
        ImportRow snapshot = new()
        {
            Site = report.Site,
            Updated = report.Updated ?? throw new InvalidOperationException("Отсутствует дата импорта."),
            Issues = report.Issues.Select(ToRow).ToList()
        };

        await StageCatalogAsync(report.Site, report.Projects, ct);
        await StageIconsAsync(report.Site, IconKind.IssueType, report.Issues.Select(issue => issue.TypeId), ct);
        await imports.Query().ExecuteDeleteAsync(ct);
        writer.Create(snapshot);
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
        await StageIconsAsync(site, IconKind.Project, projects.Select(project => project.Id), ct);
    }

    /// <summary>Сверяет только ключи одного вида иконок, не загружая картинки при импорте.</summary>
    private async Task StageIconsAsync(string site, IconKind kind, IEnumerable<string?> ids, CancellationToken ct)
    {
        string[] current = ids.OfType<string>().Where(id => id.Length > 0).Distinct().ToArray();
        IQueryable<IconRow> rows = icons.Query().Where(row => row.Kind == kind);

        await rows.Where(row => row.Site != site || !current.Contains(row.Id)).ExecuteDeleteAsync(ct);

        List<string> retained = await rows.Select(row => row.Id).ToListAsync(ct);
        iconWriter.CreateRange(current.Except(retained).Select(id => new IconRow
        {
            Site = site,
            Kind = kind,
            Id = id
        }).ToList());
    }

    /// <summary>Обновляет профили без чтения картинок и сохраняет авторов вне текущего отчёта.</summary>
    private async Task StageUsersAsync(
        string site, IReadOnlyCollection<JiraUser> users, bool fullImport, CancellationToken ct)
    {
        IQueryable<AvatarRow> rows = avatars.Query(asNoTracking: true).Where(row => row.Site == site);
        if (fullImport)
        {
            await avatars.Query().Where(row => row.Site != site).ExecuteDeleteAsync(ct);
        }
        else
        {
            string[] ids = users.Select(user => user.AccountId).ToArray();
            rows = rows.Where(row => ids.Contains(row.Id));
        }

        var existing = await rows.Select(row => new { row.Id, row.DisplayName, row.Url })
            .ToDictionaryAsync(row => row.Id, ct);
        List<AvatarRow> added = [];
        foreach (JiraUser user in users)
        {
            if (!existing.TryGetValue(user.AccountId, out var saved))
            {
                added.Add(new AvatarRow
                {
                    Id = user.AccountId,
                    Site = site,
                    DisplayName = user.DisplayName,
                    Url = user.AvatarUrl
                });
                continue;
            }

            string? url = user.AvatarUrl;
            if (!fullImport && string.IsNullOrWhiteSpace(url))
            {
                url = saved.Url;
            }

            if (saved.DisplayName == user.DisplayName && saved.Url == url)
            {
                continue;
            }

            IQueryable<AvatarRow> profile = avatars.Query()
                .Where(row => row.Site == site && row.Id == user.AccountId);

            if (saved.Url != url)
            {
                await profile.ExecuteUpdateAsync(setters => setters
                    .SetProperty(row => row.DisplayName, user.DisplayName)
                    .SetProperty(row => row.Url, url)
                    .SetProperty(row => row.Image, (byte[]?)null)
                    .SetProperty(row => row.MediaType, (string?)null)
                    .SetProperty(row => row.Checked, (DateTimeOffset?)null), ct);
            }
            else
            {
                await profile.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.DisplayName, user.DisplayName), ct);
            }
        }

        if (added.Count > 0)
        {
            avatarWriter.CreateRange(added);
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
