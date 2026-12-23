using System.Text.Json;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using static JiraTimeline.Infrastructure.Jira.JiraReader;

namespace JiraTimeline.Infrastructure.Jira;

/// <summary>Собирает доступное содержимое задачи без запросов к адресам вложений и профилей.</summary>
internal class IssueContentReader(IssueRequests requests, ILogger? logger)
{
    /// <summary>Проверяет принадлежность объектов и задаёт стабильный порядок независимо от выдачи Jira.</summary>
    public async Task<IssueContent> ReadAsync(string id, JsonElement fields, CancellationToken ct)
    {
        List<JiraAttachment> attachments = [];
        HashSet<string> attachmentIds = [];
        if (fields.TryGetProperty("attachment", out JsonElement files) && files.ValueKind != JsonValueKind.Null)
        {
            foreach (JsonElement file in files.EnumerateArray())
            {
                string fileId = CheckId(file, id, attachmentIds);
                long size = file.GetProperty("size").GetInt64();
                if (size < 0)
                {
                    throw SyncFailure.Invalid("Некорректный размер вложения Jira.");
                }

                attachments.Add(new JiraAttachment(fileId, Required(file, "filename"), size, Optional(file, "mimeType"),
                    ParseDate(Required(file, "created")), Author(file, "author")));
            }
        }

        List<JiraDiscussionItem> comments = await JiraPageChange.ReadAsync(
            first => CommentsAsync(id, fields, first, ct), logger, ct);
        return new IssueContent(Body(fields, "description"), Author(fields, "creator"), Date(fields, "updated"),
            comments.OrderBy(item => item.Note.Created).ThenBy(item => item.Id, StringComparer.Ordinal).ToList(),
            attachments.OrderBy(file => file.Id, StringComparer.Ordinal).ToList());
    }

    /// <summary>Учитывает фактическую длину страниц, включая первую страницу из поиска.</summary>
    private async Task<List<JiraDiscussionItem>> CommentsAsync(string id, JsonElement fields, bool useEmbedded, CancellationToken ct)
    {
        List<JiraDiscussionItem> items = [];
        HashSet<string> seen = [];
        int? total = null;
        while (true)
        {
            int start = items.Count;
            JsonElement page;
            // Вложенная выдача может содержать только последние комментарии. Читаем с нуля через API.
            if (useEmbedded && start == 0 && fields.TryGetProperty("comment", out JsonElement embedded)
                && embedded.ValueKind == JsonValueKind.Object && IsFirstPage(embedded))
            {
                page = embedded;
            }
            else
            {
                string path = FormattableString.Invariant(
                    $"issue/{Uri.EscapeDataString(id)}/comment?startAt={start}&maxResults=100&orderBy=created");
                page = await requests.GetAsync(path, id, "comment", ct);
            }

            total = JiraPageChange.Check(page, start, total, id, "Обсуждение изменилось во время загрузки.");

            foreach (JsonElement row in page.GetProperty("comments").EnumerateArray())
            {
                string commentId = CheckId(row, id, seen);
                JiraNote note = Note(row, "body");
                if (note.Created is null)
                {
                    throw SyncFailure.Invalid("Отсутствует дата комментария Jira.");
                }

                items.Add(new JiraDiscussionItem(commentId, Author(row, "author"), note));
            }

            if (items.Count == total)
            {
                return items;
            }

            if (items.Count == start || items.Count > total)
            {
                throw SyncFailure.Invalid("Неполная страница обсуждения Jira.");
            }
        }
    }

    /// <summary>Отличает хвост обсуждения от недопустимого отрицательного смещения.</summary>
    private static bool IsFirstPage(JsonElement embedded)
    {
        int start = embedded.GetProperty("startAt").GetInt32();
        if (start < 0)
        {
            throw SyncFailure.Invalid("Отрицательное смещение страницы Jira.");
        }

        return start == 0;
    }

    /// <summary>Не допускает повтор записи внутри задачи и проверяет владельца.</summary>
    private static string CheckId(JsonElement row, string issueId, HashSet<string> seen)
    {
        string id = Required(row, "id");
        if (!seen.Add(id) || row.TryGetProperty("issueId", out JsonElement owner) && owner.GetString() != issueId)
        {
            throw SyncFailure.Invalid("Повтор записи Jira или неверная привязка к задаче.");
        }

        return id;
    }

    /// <summary>Читает метаданные даже при пустом или удалённом тексте списания.</summary>
    internal static JiraNote Note(JsonElement row, string field)
    {
        JsonElement? visibility = null;
        if (row.TryGetProperty("visibility", out JsonElement limit) && limit.ValueKind != JsonValueKind.Null)
        {
            visibility = limit.Clone();
        }

        bool? external = null;
        if (row.TryGetProperty("jsdPublic", out JsonElement flag) && flag.ValueKind != JsonValueKind.Null)
        {
            external = flag.GetBoolean();
        }

        return new JiraNote(Body(row, field), Date(row, "created"), Date(row, "updated"),
            Author(row, "updateAuthor"), visibility, external);
    }

    /// <summary>Отличает отсутствие содержимого от пустой строки или пустого документа.</summary>
    private static JiraBody? Body(JsonElement row, string field)
    {
        if (!row.TryGetProperty(field, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind is not (JsonValueKind.Object or JsonValueKind.String))
        {
            throw SyncFailure.Invalid("Неизвестный формат текста Jira.");
        }

        return new JiraBody(value.Clone(), WorklogText.Read(row, field) ?? "");
    }

    /// <summary>Учитывает скрытый профиль автора.</summary>
    private static JiraAuthor? Author(JsonElement row, string field)
    {
        if (!row.TryGetProperty(field, out JsonElement author) || author.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return new JiraAuthor(Optional(author, "accountId"), Optional(author, "displayName"));
    }

    /// <summary>Приводит доступные даты создания и изменения к UTC.</summary>
    private static DateTimeOffset? Date(JsonElement row, string field)
    {
        if (Optional(row, field) is string value)
        {
            return ParseDate(value);
        }

        return null;
    }
}
