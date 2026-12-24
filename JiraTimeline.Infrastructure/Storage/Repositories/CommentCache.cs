using System.Linq.Expressions;
using System.Text.Json;
using EFCoreLibrary.Abstractions.Database.Repository.Base;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Изолирует просмотренные страницы и списания разных редакций задачи.</summary>
public class CommentCache(
    IContextQueryRepository<ImportRow, TimelineContext> imports,
    IContextQueryRepository<CommentRow, TimelineContext> comments,
    IContextGetItemByPredicateRepository<CommentRow, TimelineContext> reader,
    IContextCreateItemRepository<CommentRow, TimelineContext> writer) : ICommentRepository
{
    /// <inheritdoc />
    public async Task<CachedComment<IReadOnlyList<JiraDiscussionItem>>?> SnapshotAsync(
        string site, string key, Guid revision, CancellationToken ct)
    {
        var saved = await imports.Query(asNoTracking: true)
            .Where(report => report.Site == site)
            .SelectMany(report => report.Issues, (report, issue) => new { report.Updated, Issue = issue })
            .Where(row => row.Issue.Key == key && row.Issue.ContentRevision == revision)
            .Select(row => new { row.Updated, row.Issue.Content, row.Issue.History })
            .SingleOrDefaultAsync(ct);
        if (saved?.Content is null)
        {
            return null;
        }

        return new CachedComment<IReadOnlyList<JiraDiscussionItem>>(saved.Content.Comments,
            saved.History?.ObservedAt ?? saved.Updated);
    }

    /// <inheritdoc />
    public async Task<CachedComment<string>?> PublishedWorklogAsync(
        string site, string key, string id, Guid revision, CancellationToken ct)
    {
        var saved = await imports.Query(asNoTracking: true)
            .Where(report => report.Site == site)
            .SelectMany(report => report.Issues, (report, issue) => new { report.Updated, Issue = issue })
            .Where(row => row.Issue.Key == key && row.Issue.ContentRevision == revision)
            .SelectMany(row => row.Issue.Entries.Where(entry => entry.Id == id),
                (row, entry) => new { row.Updated, row.Issue.History, entry.Note })
            .SingleOrDefaultAsync(ct);
        if (saved is null)
        {
            return null;
        }

        return new CachedComment<string>(saved.Note?.Body?.Text ?? "", saved.History?.ObservedAt ?? saved.Updated);
    }

    /// <inheritdoc />
    public Task<string?> ResolveAsync(string site, string key, string? worklogId, CancellationToken ct)
    {
        IQueryable<IssueRow> selected = imports.Query(asNoTracking: true)
            .Where(report => report.Site == site).SelectMany(report => report.Issues)
            .Where(issue => issue.Key == key && (worklogId == null || issue.Entries.Any(log => log.Id == worklogId)));
        return Addresses(selected).SingleOrDefaultAsync(ct);
    }

    /// <summary>Для старых снимков сохраняет исходную адресацию до первой полной загрузки.</summary>
    internal static IQueryable<string> Addresses(IQueryable<IssueRow> issues)
    {
        return issues.Select(issue => issue.ContentRevision != null
            ? "revision:" + issue.ContentRevision.Value.ToString()
            : issue.JiraId == null ? "key:" + issue.Key : "id:" + issue.JiraId);
    }

    /// <inheritdoc />
    public async Task<CachedComment<T>?> FindAsync<T>(CommentKey key, CancellationToken ct) where T : notnull
    {
        CommentRow? row = await reader.GetItemByPredicateAsync(ByKey(key), asNoTracking: true, ct: ct);
        if (row is null)
        {
            return null;
        }

        T value = JsonSerializer.Deserialize<T>(row.Payload)
            ?? throw new InvalidDataException("Пустое содержимое кэша комментариев.");

        return new CachedComment<T>(value, row.LoadedAt);
    }

    /// <inheritdoc />
    public void Add<T>(CommentKey key, CachedComment<T> data) where T : notnull
    {
        writer.Create(new CommentRow
        {
            Site = key.Site, IssueId = key.IssueId, WorklogId = key.WorklogId,
            Start = key.Start, Descending = key.Descending,
            Payload = JsonSerializer.Serialize(data.Value), LoadedAt = data.LoadedAt
        });
    }

    /// <inheritdoc />
    public async Task<bool> TryUpdateAsync<T>(CommentKey key, CachedComment<T> data, DateTimeOffset previous,
        CancellationToken ct) where T : notnull
    {
        string payload = JsonSerializer.Serialize(data.Value);

        int changed = await comments.Query().Where(ByKey(key)).Where(row => row.LoadedAt == previous)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Payload, payload)
                .SetProperty(row => row.LoadedAt, data.LoadedAt), ct);

        return changed == 1;
    }

    /// <summary>Сопоставляет все части первичного ключа страницы или списания.</summary>
    private static Expression<Func<CommentRow, bool>> ByKey(CommentKey key)
    {
        return row => row.Site == key.Site && row.IssueId == key.IssueId && row.WorklogId == key.WorklogId
            && row.Start == key.Start && row.Descending == key.Descending;
    }
}
