using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HttpClientLibrary.Abstractions;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using Microsoft.Extensions.Options;

namespace JiraTimeline.Infrastructure.Jira;

/// <summary>Читает курсор поиска и отдельную пагинацию worklog независимо друг от друга.</summary>
public class JiraReader(IHttpApiClient client, IOptions<JiraOptions> options) : IJiraSource
{
    private const string FIELDS = "summary,project,issuetype,status,priority,assignee,created,resolutiondate,statuscategorychangedate,worklog";
    public string Site => options.Value.Site;

    /// <inheritdoc />
    public async Task<IReadOnlyList<JiraProject>> ReadProjectsAsync(CancellationToken ct)
    {
        // Поиск может вернуть анонимный результат даже с недействительным токеном.
        JsonElement profile = await GetAsync("myself", ct);
        _ = Required(profile, "accountId");

        List<JiraProject> projects = [];
        HashSet<string> ids = [];
        HashSet<string> keys = new(StringComparer.OrdinalIgnoreCase);
        int? total = null;
        while (true)
        {
            int start = projects.Count;
            string path = $"project/search?startAt={start}&maxResults=100&orderBy=key";
            JsonElement page = await GetAsync(path, ct);
            int count = page.GetProperty("total").GetInt32();
            total ??= count;
            if (page.GetProperty("startAt").GetInt32() != start || count != total)
            {
                throw new InvalidDataException("Состав проектов изменился во время загрузки.");
            }

            foreach (JsonElement row in page.GetProperty("values").EnumerateArray())
            {
                JiraProject project = new(Required(row, "id"), Required(row, "key"), Required(row, "name"));
                if (!ids.Add(project.Id) || !keys.Add(project.Key))
                {
                    throw new InvalidDataException("Повтор проекта в справочнике Jira.");
                }

                projects.Add(project);
            }

            bool last = page.GetProperty("isLast").GetBoolean();
            if (last && projects.Count == total)
            {
                return projects;
            }

            if (last || projects.Count >= total || projects.Count == start)
            {
                throw new InvalidDataException("Неполный справочник проектов Jira.");
            }
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<JiraUser>> ReadUsersAsync(CancellationToken ct)
    {
        List<JiraUser> users = [];
        HashSet<string> ids = [];

        // Jira возвращает массив без total. Даже короткая страница может быть не последней.
        while (true)
        {
            string path = $"users/search?startAt={users.Count}&maxResults=100";
            JsonElement page = await GetAsync(path, ct);
            if (page.GetArrayLength() == 0)
            {
                if (users.Count == 0)
                {
                    throw new InvalidDataException("Jira вернула пустой справочник пользователей.");
                }

                return users;
            }

            foreach (JsonElement row in page.EnumerateArray())
            {
                string id = Required(row, "accountId");
                if (!ids.Add(id))
                {
                    throw new InvalidDataException("Повтор пользователя в справочнике Jira.");
                }

                bool? active = null;
                if (row.TryGetProperty("active", out JsonElement flag) && flag.ValueKind != JsonValueKind.Null)
                {
                    active = flag.GetBoolean();
                }

                users.Add(new JiraUser(id, Required(row, "displayName"), AvatarUrl(row), active, AccountType(row)));
            }
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<Issue> ReadAsync([EnumeratorCancellation] CancellationToken ct)
    {
        const string JQL = "statusCategory = Done AND created <= now() ORDER BY created ASC, key ASC";
        string search = $"search/jql?maxResults=100&fields={FIELDS}&jql=" + Uri.EscapeDataString(JQL);
        string path = search;
        HashSet<string> cursors = [];
        HashSet<string> issues = [];
        HashSet<string> entries = [];
        PriorityPalette palette = new(client);

        while (true)
        {
            JsonElement page = await GetAsync(path, ct);
            foreach (JsonElement row in page.GetProperty("issues").EnumerateArray())
            {
                string key = Required(row, "key");
                if (!issues.Add(key))
                {
                    throw new InvalidDataException("Повтор задачи в выдаче Jira.");
                }

                JsonElement fields = row.GetProperty("fields");
                List<TimeEntry> logs = await ReadEntriesAsync(key, fields, entries, ct);

                string? priorityColor = await palette.FindAsync(fields, ct);
                yield return ParseIssue(key, fields, logs, priorityColor);
            }

            string? token = Optional(page, "nextPageToken");
            if (string.IsNullOrEmpty(token))
            {
                if (page.TryGetProperty("isLast", out JsonElement last) && !last.GetBoolean())
                {
                    throw new InvalidDataException("Нет курсора следующей страницы Jira.");
                }

                yield break;
            }

            if (!cursors.Add(token))
            {
                throw new InvalidDataException("Повтор курсора Jira.");
            }

            path = search + "&nextPageToken=" + Uri.EscapeDataString(token);
        }
    }

    /// <summary>Использует вложенную первую страницу и догружает только недостающие записи.</summary>
    private async Task<List<TimeEntry>> ReadEntriesAsync(
        string key, JsonElement fields, HashSet<string> seen, CancellationToken ct)
    {
        List<TimeEntry> entries = [];
        int? total = null;

        while (true)
        {
            JsonElement page;
            if (entries.Count == 0 && fields.TryGetProperty("worklog", out JsonElement embedded)
                && embedded.ValueKind == JsonValueKind.Object)
            {
                page = embedded;
            }
            else
            {
                string resource = $"issue/{Uri.EscapeDataString(key)}/worklog?startAt={entries.Count}&maxResults=100";
                page = await GetAsync(resource, ct);
            }

            int count = page.GetProperty("total").GetInt32();
            total ??= count;
            int start = entries.Count;
            if (page.GetProperty("startAt").GetInt32() != start || total != count)
            {
                throw new InvalidDataException("Набор списаний изменился во время загрузки.");
            }

            foreach (JsonElement log in page.GetProperty("worklogs").EnumerateArray())
            {
                string id = Required(log, "id");
                int seconds = log.GetProperty("timeSpentSeconds").GetInt32();
                if (seconds <= 0 || !seen.Add(id))
                {
                    throw new InvalidDataException("Некорректное или повторное списание.");
                }

                JsonElement author = log.GetProperty("author");
                entries.Add(new TimeEntry(id, ParseDate(Required(log, "started")), seconds,
                    Required(author, "accountId"), Required(author, "displayName"), WorklogText.Read(log),
                    AvatarUrl(author), AccountType(author)));
            }

            if (entries.Count == total)
            {
                return entries;
            }

            if (entries.Count == start || entries.Count > total)
            {
                throw new InvalidDataException("Неполная страница списаний.");
            }
        }
    }

    /// <summary>В процессах без Resolution явно помечает дату смены категории.</summary>
    private static Issue ParseIssue(string key, JsonElement fields, List<TimeEntry> entries, string? priorityColor)
    {
        string? resolution = Optional(fields, "resolutiondate");
        DateTimeOffset resolved = ParseDate(resolution ?? Required(fields, "statuscategorychangedate"));
        DateTimeOffset created = ParseDate(Required(fields, "created"));
        if (resolved < created)
        {
            throw new InvalidDataException("Задача завершилась раньше создания.");
        }

        string assignee = "Без исполнителя";
        string? avatar = null;
        string? accountType = null;
        string account = "";
        if (fields.TryGetProperty("assignee", out JsonElement user) && user.ValueKind == JsonValueKind.Object)
        {
            account = Required(user, "accountId");
            assignee = Required(user, "displayName");
            avatar = AvatarUrl(user);
            accountType = AccountType(user);
        }

        string priority = "Без приоритета";
        if (fields.TryGetProperty("priority", out JsonElement value) && value.ValueKind == JsonValueKind.Object)
        {
            priority = Required(value, "name");
        }

        JsonElement status = fields.GetProperty("status");
        string? color = null;
        if (status.TryGetProperty("statusCategory", out JsonElement category) && category.ValueKind == JsonValueKind.Object)
        {
            color = Optional(category, "colorName");
        }

        JsonElement type = fields.GetProperty("issuetype");
        return new Issue(key, Required(fields, "summary"), Required(fields.GetProperty("project"), "key"),
            Required(type, "name"), Required(status, "name"),
            priority, account, assignee, created, resolved, resolution is null, entries, color, priorityColor,
            Optional(type, "id"), avatar, accountType);
    }

    /// <summary>Извлекает тип аккаунта, если Jira передала его в профиле участника.</summary>
    internal static string? AccountType(JsonElement user)
    {
        return Optional(user, "accountType");
    }

    /// <summary>Единый размер аватара во всех источниках данных пользователя.</summary>
    internal static string? AvatarUrl(JsonElement user)
    {
        if (user.TryGetProperty("avatarUrls", out JsonElement urls) && urls.ValueKind == JsonValueKind.Object)
        {
            return Optional(urls, "48x48");
        }

        return null;
    }

    /// <summary>Передаёт запрос библиотеке с настроенной авторизацией.</summary>
    private async Task<JsonElement> GetAsync(string path, CancellationToken ct)
    {
        return await client.GetAsync<JsonElement>(path, null, ct);
    }

    /// <summary>Разбирает смещения Jira вида +0300 и стандартный ISO 8601.</summary>
    internal static DateTimeOffset ParseDate(string value)
    {
        if (value.Length >= 5 && value[^5] is '+' or '-')
        {
            value = value.Insert(value.Length - 2, ":");
        }

        return DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
    }

    /// <summary>Отличает необязательные значения от отсутствующих обязательных полей.</summary>
    private static string? Optional(JsonElement obj, string name)
    {
        if (obj.TryGetProperty(name, out JsonElement value))
        {
            return value.GetString();
        }

        return null;
    }

    /// <summary>Не допускает незаметной потери данных при изменении контракта Jira.</summary>
    private static string Required(JsonElement obj, string name)
    {
        string? value = Optional(obj, name);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidDataException($"Нет обязательного поля Jira {name}.");
        }

        return value;
    }
}
