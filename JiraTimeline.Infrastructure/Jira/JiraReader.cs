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
    PriorityCache? cache = null, TimeProvider? clock = null, ILogger<JiraReader>? logger = null) : IJiraSource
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

        return await JiraPageChange.ReadAsync(_ => ReadProjectPagesAsync(ct), logger, ct);
    }

    /// <summary>Собирает справочник заново при сдвиге страниц без повторной авторизации.</summary>
    private async Task<IReadOnlyList<JiraProject>> ReadProjectPagesAsync(CancellationToken ct)
    {
        List<JiraProject> projects = [];
        HashSet<string> ids = [];
        HashSet<string> keys = new(StringComparer.OrdinalIgnoreCase);
        int? total = null;
        while (true)
        {
            int start = projects.Count;
            string path = $"project/search?startAt={start}&maxResults=100&orderBy=key";
            JsonElement page = await GetAsync(path, ct);
            total = JiraPageChange.Check(page, start, total, null, "Состав проектов изменился во время загрузки.");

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
    public IAsyncEnumerable<Issue> ReadAsync(CancellationToken ct, ICollection<UnavailableIssue>? unavailable = null)
    {
        const string JQL = "created <= now() ORDER BY created ASC, key ASC";
        return ReadIssuesAsync(JQL, true, ct, unavailable);
    }

    /// <summary>Продолжает поиск после исчерпания повторов и один раз перечитывает отложенные задачи по ID.</summary>
    private async IAsyncEnumerable<Issue> ReadIssuesAsync(string jql, bool full, [EnumeratorCancellation] CancellationToken ct,
        ICollection<UnavailableIssue>? unavailable = null)
    {
        IssueRequests requests = new(client, logger, unavailable);
        JiraIssueBatch batch = new(client, cache, clock ?? TimeProvider.System, logger, requests);
        List<(string Key, string Id)> deferred = [];
        string fields = FIELDS;
        if (full)
        {
            fields += ",worklog";
        }

        await foreach (JsonElement row in SearchAsync(jql, fields, ct))
        {
            Issue issue;
            try
            {
                issue = await batch.ReadAsync(row, full, ct);
            }
            catch (Exception failure) when (IssueRequests.IsLocal(failure))
            {
                ct.ThrowIfCancellationRequested();
                string key = Required(row, "key");
                string id = Required(row, "id");
                requests.Failed(failure, key, id, final: false);
                deferred.Add((key, id));
                continue;
            }
            catch (InvalidDataException failure) when (SyncFailure.CanDefer(failure))
            {
                ct.ThrowIfCancellationRequested();
                deferred.Add((Required(row, "key"), Required(row, "id")));
                logger?.LogWarning("Задача {Issue:l} отложена до конца поиска Jira. {Reason:l}",
                    SyncFailure.Issue(failure), SyncFailure.Reason(failure));
                continue;
            }

            yield return issue;
        }

        requests.ResetFailures();
        foreach ((string key, string id) in deferred)
        {
            ct.ThrowIfCancellationRequested();
            Issue current;
            try
            {
                current = await ReadCurrentAsync(key, id, batch, full, ct);
            }
            catch (Exception failure) when (IssueRequests.IsLocal(failure))
            {
                ct.ThrowIfCancellationRequested();
                requests.Failed(failure, key, id, final: true);
                continue;
            }

            yield return current;
        }
    }

    /// <inheritdoc />
    public async Task<Issue> ReadIssueAsync(string key, string? jiraId, CancellationToken ct)
    {
        if (!_authenticated)
        {
            await AuthenticateAsync(ct);
        }

        JiraIssueBatch batch = new(client, cache, clock ?? TimeProvider.System, logger, new IssueRequests(client));
        return await ReadCurrentAsync(key, jiraId, batch, true, ct);
    }

    /// <summary>При смене ключа проверяет постоянный ID. Для частичной загрузки списания приходят из журнала изменений.</summary>
    private async Task<Issue> ReadCurrentAsync(string key, string? jiraId, JiraIssueBatch batch, bool full, CancellationToken ct)
    {
        string issueKey = key;
        try
        {
            JsonElement row = await batch.CardAsync(jiraId ?? key, FIELDS, ct);
            string id = Required(row, "id");
            string currentKey = Required(row, "key");
            bool differentId = jiraId is not null && id != jiraId;
            bool differentLegacyKey = jiraId is null && currentKey != key;
            if (differentId || differentLegacyKey)
            {
                throw SyncFailure.Invalid("Jira вернула другую задачу.");
            }

            issueKey = currentKey;
            return await batch.ReadAsync(row, full, ct, fromSearch: false);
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
        await foreach (Issue issue in ReadIssuesAsync(jql, false, ct))
        {
            issues.Add(issue);
        }

        WorklogChanges reader = new(client);
        return await reader.ReadAsync(since, issues, ct);
    }

    /// <inheritdoc />
    public Task<List<TimeEntry>> EntriesAsync(string issueId, CancellationToken ct)
    {
        return new WorklogReader(new IssueRequests(client), logger).ReadAsync(issueId, default, ct);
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
    internal static Issue ParseIssue(string key, JsonElement fields, List<TimeEntry> entries, string? priorityColor)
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
