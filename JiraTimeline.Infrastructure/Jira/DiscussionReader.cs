using System.Globalization;
using System.Text.Json;
using HttpClientLibrary.Abstractions;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Infrastructure.Jira;

/// <summary>Читает обсуждение и точечные изменения списаний независимо от полного импорта.</summary>
public class DiscussionReader(IHttpApiClient client) : IDiscussionSource
{
    /// <inheritdoc />
    public async Task<string> WorklogAsync(string key, string id, CancellationToken ct)
    {
        string path = $"issue/{Uri.EscapeDataString(key)}/worklog/{Uri.EscapeDataString(id)}";
        JsonElement log = await client.GetAsync<JsonElement>(path, null, ct);
        if (log.GetProperty("id").GetString() != id)
        {
            throw new InvalidDataException("Идентификатор списания изменился.");
        }
        return WorklogText.Read(log) ?? "";
    }

    /// <inheritdoc />
    public async Task<CommentPage> CommentsAsync(string key, int start, bool descending, CancellationToken ct)
    {
        string offset = start.ToString(CultureInfo.InvariantCulture);
        string order = "created";
        if (descending)
        {
            order = "-created";
        }

        string path = $"issue/{Uri.EscapeDataString(key)}/comment?startAt={offset}&maxResults=20&orderBy={order}";
        JsonElement page = await client.GetAsync<JsonElement>(path, null, ct);
        int total = page.GetProperty("total").GetInt32();
        if (page.GetProperty("startAt").GetInt32() != start || total < 0)
        {
            throw new InvalidDataException("Неверная страница комментариев.");
        }

        List<IssueComment> items = [];
        HashSet<string> ids = [];
        foreach (JsonElement row in page.GetProperty("comments").EnumerateArray())
        {
            string? id = row.GetProperty("id").GetString();
            if (string.IsNullOrEmpty(id) || !ids.Add(id))
            {
                throw new InvalidDataException("Нет уникального идентификатора комментария.");
            }

            string? author = null;
            string? authorId = null;
            string? avatar = null;
            string? accountType = null;
            if (row.TryGetProperty("author", out JsonElement user) && user.ValueKind == JsonValueKind.Object)
            {
                if (user.TryGetProperty("displayName", out JsonElement displayName))
                {
                    author = displayName.GetString();
                }

                if (user.TryGetProperty("accountId", out JsonElement account))
                {
                    authorId = account.GetString();
                    avatar = JiraReader.AvatarUrl(user);
                    accountType = JiraReader.AccountType(user);
                }
            }

            DateTimeOffset created = JiraReader.ParseDate(row.GetProperty("created").GetString()!);
            DateTimeOffset? updated = null;
            if (row.TryGetProperty("updated", out JsonElement changed) && changed.ValueKind == JsonValueKind.String)
            {
                updated = JiraReader.ParseDate(changed.GetString()!);
            }

            items.Add(new IssueComment(id, author ?? "Неизвестный автор", created, updated,
                WorklogText.Read(row, "body") ?? "", authorId, avatar, accountType));
        }

        if (items.Count == 0 && start < total || items.Count > 0 && items.Count > total - start)
        {
            throw new InvalidDataException("Неполная страница комментариев.");
        }

        return new CommentPage(start, total, items);
    }
}
