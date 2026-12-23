using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HttpClientLibrary.Abstractions;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using Microsoft.Extensions.Options;

namespace JiraTimeline.Infrastructure.Jira;

/// <summary>Читает курсор поиска и отдельную пагинацию worklog независимо друг от друга.</summary>
public class JiraReader(IHttpApiClient client, IOptions<JiraOptions> options,
    PriorityCache? cache = null, TimeProvider? clock = null) : IJiraSource
{
    private const string FIELDS = "summary,project,issuetype,status,priority,assignee,created,resolutiondate,statuscategorychangedate,"
        + "description,creator,updated,comment,attachment";
    private bool _authenticated;
    public string Site => options.Value.Site;

    /// <summary>Исключает анонимную выдачу Jira при недействительном токене.</summary>
    private async Task AuthenticateAsync(CancellationToken ct)
    {
        JsonElement profile = await GetAsync("myself", ct);
        _ = Required(profile, "accountId");
        _authenticated = true;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<JiraProject>> ReadProjectsAsync(CancellationToken ct)
    {
        await AuthenticateAsync(ct);
        cache?.Clear();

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
                throw SyncFailure.Invalid("Состав проектов изменился во время загрузки.");
            }

            foreach (JsonElement row in page.GetProperty("values").EnumerateArray())
            {
                JiraProject project = new(Required(row, "id"), Required(row, "key"), Required(row, "name"));
                if (!ids.Add(project.Id) || !keys.Add(project.Key))
                {
                    throw SyncFailure.Invalid("Повтор проекта в справочнике Jira.");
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
                throw SyncFailure.Invalid("Неполный справочник проектов Jira.");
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
                    throw SyncFailure.Invalid("Jira вернула пустой справочник пользователей.");
                }

                return users;
            }

            foreach (JsonElement row in page.EnumerateArray())
            {
                string id = Required(row, "accountId");
                if (!ids.Add(id))
                {
                    throw SyncFailure.Invalid("Повтор пользователя в справочнике Jira.");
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
        const string JQL = "created <= now() ORDER BY created ASC, key ASC";
        HashSet<string> entries = [];
        IssueContentReader content = new(client);
        StatusHistoryReader history = new(client, clock ?? TimeProvider.System);
        PriorityPalette palette = new(client, cache);
        await foreach (JsonElement row in SearchAsync(JQL, FIELDS + ",worklog", ct))
        {
            yield return await ReadSearchIssueAsync(row, entries, content, history, palette, ct);
        }
    }

    /// <inheritdoc />
    public async Task<Issue> ReadIssueAsync(string key, string? jiraId, CancellationToken ct)
    {
        if (!_authenticated)
        {
            await AuthenticateAsync(ct);
        }

        string issueKey = key;
        try
        {
            string target = Uri.EscapeDataString(jiraId ?? key);
            JsonElement row = await GetAsync($"issue/{target}?fields={FIELDS}", ct);
            string id = Required(row, "id");
            string currentKey = Required(row, "key");
            bool differentId = jiraId is not null && id != jiraId;
            bool differentLegacyKey = jiraId is null && currentKey != key;
            if (differentId || differentLegacyKey)
            {
                throw SyncFailure.Invalid("Jira вернула другую задачу.");
            }

            issueKey = currentKey;
            JsonElement fields = row.GetProperty("fields");
            PriorityPalette palette = new(client, cache);
            string? color = await palette.FindAsync(fields, ct);
            List<TimeEntry> logs = await ReadEntriesAsync(id, default, [], ct);
            IssueContent content = await new IssueContentReader(client).ReadAsync(id, fields, ct);

            Issue issue = ParseIssue(currentKey, fields, logs, color);
            StatusHistoryReader history = new(client, clock ?? TimeProvider.System);
            return issue with { JiraId = id, Content = content, History = await history.ReadAsync(id, issue, ct) };
        }
        catch (Exception failure) when (!ct.IsCancellationRequested)
        {
            SyncFailure.SetIssue(failure, issueKey, jiraId);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<JiraChanges> ChangesAsync(DateTimeOffset since, CancellationToken ct)
    {
        if (!_authenticated)
        {
            await AuthenticateAsync(ct);
        }

        // Относительный интервал не зависит от часового пояса профиля Jira.
        TimeSpan elapsed = (clock ?? TimeProvider.System).GetUtcNow() - since;
        int minutes = Math.Max(1, (int)Math.Ceiling(elapsed.TotalMinutes));
        string jql = FormattableString.Invariant($"updated >= \"-{minutes}m\" AND created <= now() ORDER BY updated ASC, key ASC");
        List<Issue> issues = [];
        IssueContentReader content = new(client);
        StatusHistoryReader history = new(client, clock ?? TimeProvider.System);
        PriorityPalette palette = new(client, cache);
        await foreach (JsonElement row in SearchAsync(jql, FIELDS, ct))
        {
            issues.Add(await ReadSearchIssueAsync(row, null, content, history, palette, ct));
        }

        WorklogChanges reader = new(client);
        return await reader.ReadAsync(since, issues, ct);
    }

    /// <summary>Привязывает ошибку к строке поиска. При частичной загрузке списания читаются отдельно.</summary>
    private async Task<Issue> ReadSearchIssueAsync(JsonElement row, HashSet<string>? seen, IssueContentReader content,
        StatusHistoryReader history, PriorityPalette palette, CancellationToken ct)
    {
        string key = Required(row, "key");
        string id = Required(row, "id");
        try
        {
            JsonElement fields = row.GetProperty("fields");
            List<TimeEntry> logs = [];
            if (seen is not null)
            {
                logs = await ReadEntriesAsync(id, fields, seen, ct);
            }

            string? color = await palette.FindAsync(fields, ct);
            Issue issue = ParseIssue(key, fields, logs, color);
            return issue with
            {
                JiraId = id,
                Content = await content.ReadAsync(id, fields, ct),
                History = await history.ReadAsync(id, issue, ct)
            };
        }
        catch (Exception failure) when (!ct.IsCancellationRequested)
        {
            SyncFailure.SetIssue(failure, key, id);
            throw;
        }
    }

    /// <inheritdoc />
    public Task<List<TimeEntry>> EntriesAsync(string issueId, CancellationToken ct)
    {
        return ReadEntriesAsync(issueId, default, [], ct);
    }

    /// <summary>Обходит выдачу Jira по курсору и отбрасывает неполный или нестабильный результат.</summary>
    private async IAsyncEnumerable<JsonElement> SearchAsync(string jql, string fields,
        [EnumeratorCancellation] CancellationToken ct)
    {
        string search = $"search/jql?maxResults=100&fields={fields}&jql=" + Uri.EscapeDataString(jql);
        string path = search;
        HashSet<string> cursors = [];
        HashSet<string> issues = [];
        HashSet<string> ids = [];

        while (true)
        {
            JsonElement page = await GetAsync(path, ct);
            foreach (JsonElement row in page.GetProperty("issues").EnumerateArray())
            {
                string? key = null;
                string? id = null;
                try
                {
                    key = Optional(row, "key");
                    id = Required(row, "id");
                    if (string.IsNullOrWhiteSpace(key))
                    {
                        throw SyncFailure.MissingField("key");
                    }

                    if (!issues.Add(key) || !ids.Add(id))
                    {
                        throw SyncFailure.Invalid("Повтор задачи в выдаче Jira.");
                    }
                }
                catch (Exception failure) when (!ct.IsCancellationRequested)
                {
                    SyncFailure.SetIssue(failure, key, id);
                    throw;
                }

                yield return row;
            }

            string? token = Optional(page, "nextPageToken");
            if (string.IsNullOrEmpty(token))
            {
                if (page.TryGetProperty("isLast", out JsonElement last) && !last.GetBoolean())
                {
                    throw SyncFailure.Invalid("Нет курсора следующей страницы Jira.");
                }

                yield break;
            }

            if (!cursors.Add(token))
            {
                throw SyncFailure.Invalid("Повтор курсора Jira.");
            }

            path = search + "&nextPageToken=" + Uri.EscapeDataString(token);
        }
    }

    /// <summary>Использует вложенную первую страницу и догружает только недостающие записи.</summary>
    private async Task<List<TimeEntry>> ReadEntriesAsync(
        string issueId, JsonElement fields, HashSet<string> seen, CancellationToken ct)
    {
        List<TimeEntry> entries = [];
        int? total = null;

        while (true)
        {
            JsonElement page;
            if (entries.Count == 0 && fields.ValueKind == JsonValueKind.Object
                && fields.TryGetProperty("worklog", out JsonElement embedded)
                && embedded.ValueKind == JsonValueKind.Object)
            {
                page = embedded;
            }
            else
            {
                string resource = $"issue/{Uri.EscapeDataString(issueId)}/worklog?startAt={entries.Count}&maxResults=100";
                page = await GetAsync(resource, ct);
            }

            int count = page.GetProperty("total").GetInt32();
            total ??= count;
            int start = entries.Count;
            if (page.GetProperty("startAt").GetInt32() != start || total != count)
            {
                throw SyncFailure.Invalid("Набор списаний изменился во время загрузки.");
            }

            foreach (JsonElement log in page.GetProperty("worklogs").EnumerateArray())
            {
                if (log.TryGetProperty("issueId", out JsonElement owner) && owner.GetString() != issueId)
                {
                    throw SyncFailure.Invalid("Списание принадлежит другой задаче.");
                }

                string id = Required(log, "id");
                if (!seen.Add(id))
                {
                    throw SyncFailure.Invalid("Повторное списание.");
                }

                entries.Add(ParseEntry(log, id));
            }

            if (entries.Count == total)
            {
                return entries;
            }

            if (entries.Count == start || entries.Count > total)
            {
                throw SyncFailure.Invalid("Неполная страница списаний.");
            }
        }
    }

    /// <summary>Проверяет одинаковый контракт списания при полной и частичной загрузке.</summary>
    internal static TimeEntry ParseEntry(JsonElement log, string id)
    {
        int seconds = log.GetProperty("timeSpentSeconds").GetInt32();
        if (seconds <= 0)
        {
            throw SyncFailure.Invalid("Некорректная длительность списания.");
        }

        JsonElement author = log.GetProperty("author");
        return new TimeEntry(id, ParseDate(Required(log, "started")), seconds,
            Required(author, "accountId"), Required(author, "displayName"), null,
            AvatarUrl(author), AccountType(author)) { Note = IssueContentReader.Note(log, "comment") };
    }

    /// <summary>Определяет завершение по категории Jira. У открытой задачи может остаться старая дата решения.</summary>
    private static Issue ParseIssue(string key, JsonElement fields, List<TimeEntry> entries, string? priorityColor)
    {
        JsonElement status = fields.GetProperty("status");
        JsonElement category = status.GetProperty("statusCategory");
        string categoryKey = Required(category, "key");
        DateTimeOffset created = ParseDate(Required(fields, "created"));
        DateTimeOffset? resolved = null;
        bool byStatus = false;
        if (categoryKey == "done")
        {
            string? resolution = Optional(fields, "resolutiondate");
            byStatus = resolution is null;
            resolved = ParseDate(resolution ?? Required(fields, "statuscategorychangedate"));
        }
        else if (categoryKey is not ("new" or "indeterminate"))
        {
            throw SyncFailure.Invalid("Неизвестная категория статуса задачи.");
        }

        if (resolved < created)
        {
            throw SyncFailure.Invalid("Задача завершилась раньше создания.");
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

        string? color = Optional(category, "colorName");

        JsonElement type = fields.GetProperty("issuetype");
        return new Issue(key, Required(fields, "summary"), Required(fields.GetProperty("project"), "key"),
            Required(type, "name"), Required(status, "name"),
            priority, account, assignee, created, resolved, byStatus, entries, color, priorityColor,
            Optional(type, "id"), avatar, accountType, Optional(status, "id"));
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
    internal static string? Optional(JsonElement obj, string name)
    {
        if (obj.TryGetProperty(name, out JsonElement value))
        {
            return value.GetString();
        }

        return null;
    }

    /// <summary>Не допускает незаметной потери данных при изменении контракта Jira.</summary>
    internal static string Required(JsonElement obj, [ConstantExpected] string name)
    {
        string? value = Optional(obj, name);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw SyncFailure.MissingField(name);
        }

        return value;
    }
}
