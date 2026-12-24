using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using HttpClientLibrary.Clients;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Infrastructure.Jira;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace JiraTimeline.Tests;

/// <summary>Проверяет импорт через DLL клиента без сети.</summary>
public class JiraImportTests
{
    private const string PROFILE = """{"accountId":"owner"}""";
    private const string USERS = """
        [{"accountId":"owner","accountType":"atlassian","displayName":"Администратор","avatarUrls":{"48x48":"https://example.org/owner.png"}},
         {"accountId":"bob","displayName":"Борис"}]
        """;
    private const string PROJECTS = """
        {"startAt":0,"isLast":true,"total":1,"values":[{"id":"7","key":"ABC","name":"Работа"}]}
        """;
    private const string FIRST_PROJECT = """
        {"startAt":0,"isLast":false,"total":2,"values":[{"id":"7","key":"ABC","name":"Работа"}]}
        """;
    private const string SECOND_PROJECT = """
        {"startAt":1,"isLast":true,"total":2,"values":[{"id":"8","key":"XYZ","name":"Без задач"}]}
        """;
    private const string PAGE = """
        {"issues":[{"id":"101","key":"ABC-1","fields":{
          "comment":{"startAt":0,"total":0,"comments":[]},
          "summary":"Обновить отчёт","project":{"key":"ABC"},"issuetype":{"name":"Task"},"priority":{"name":"Средний","statusColor":"#348BEF"},
          "status":{"id":"17","name":"В работе","statusCategory":{"key":"indeterminate","colorName":"green"}},"assignee":null,"resolutiondate":"2026-03-03T09:00:00.000+0300",
          "created":"2026-03-01T10:00:00.000+0300","worklog":{"startAt":0,"total":2,"worklogs":[
            {"id":"1","started":"2026-03-01T23:00:00.000+0300","timeSpentSeconds":600,
             "comment":{"type":"doc","content":[{"type":"paragraph","content":[
                {"type":"text","text":"WorklogBody"},{"type":"hardBreak"},{"type":"mention","attrs":{"text":"@bob"}}]}]},
             "author":{"accountId":"anna","accountType":"customer","displayName":"Анна","avatarUrls":{"48x48":"https://example.org/avatar.png"}}}
          ]}
        }}],"isLast":false,"nextPageToken":"a+b"}
        """;
    private const string MORE = """
        {"startAt":1,"total":2,"worklogs":[
          {"id":"2","started":"2026-03-02T09:00:00.000+0300","timeSpentSeconds":3600,
           "comment":"PlainBody","author":{"accountId":"bob","displayName":"Борис"}}
        ]}
        """;
    private const string LAST = """
        {"issues":[{"id":"102","key":"ABC-2","fields":{
          "comment":{"startAt":0,"total":0,"comments":[]},
          "summary":"Правка","project":{"key":"ABC"},"issuetype":{"name":"Bug","id":"10001"},
          "status":{"id":"18","name":"Готово","statusCategory":{"key":"done"}},"assignee":{"accountId":"bob","accountType":"app","displayName":"Борис","avatarUrls":{"48x48":"https://example.org/bob.png"}},
          "created":"2026-03-01T09:00:00Z","resolutiondate":null,
          "statuscategorychangedate":"2026-03-02T09:00:00Z","worklog":{"startAt":0,"total":0,"worklogs":[]}
        }}],"isLast":true}
        """;

    /// <summary>Проверяет пагинацию и приватность импорта.</summary>
    [Fact]
    public async Task PublishesCompletePagesWithUtcDatesAndAuthorIds()
    {
        // Arrange
        const string inactive = """[{"accountId":"inactive","displayName":"Олег","active":false}]""";
        using Replies handler = new(PROFILE, FIRST_PROJECT, SECOND_PROJECT, USERS, inactive, "[]",
            PAGE, MORE, ImageClient.NO_CHANGES, LAST, ImageClient.NO_CHANGES);
        using HttpClient http = new(handler);
        ReportStoreStub store = new();
        Events events = new();
        SyncQueue queue = new();
        SyncService service = new(Reader(http), store, store, new ScheduleStub(), queue, TimeProvider.System, events);

        // Act
        await service.RunAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(store.Saved);
        Assert.Equal(4, store.Users.Count);
        Assert.Contains(new JiraUser("owner", "Администратор", "https://example.org/owner.png", AccountType: "atlassian"), store.Users);
        Assert.Contains(new JiraUser("inactive", "Олег", null, false), store.Users);
        Assert.Contains(new JiraUser("bob", "Борис", "https://example.org/bob.png", AccountType: "app"), store.Users);
        Assert.Contains(new JiraUser("anna", "Анна", "https://example.org/avatar.png", AccountType: "customer"), store.Users);
        Assert.Equal(2, store.Saved.Issues.Count);
        Issue task = store.Saved.Issues[0];
        Assert.Equal(4200, task.Entries.Sum(item => item.Seconds));
        Assert.Equal("green", task.StatusColor);
        Assert.Equal("#348BEF", task.PriorityColor);
        Assert.Null(store.Saved.Issues[1].PriorityColor);
        Assert.Null(store.Saved.Issues[1].StatusColor);
        Assert.All(task.Entries, entry => Assert.Null(entry.Comment));
        Assert.Equal("https://example.org/avatar.png", task.Entries[0].AvatarUrl);
        Assert.Null(task.TypeId);
        Assert.Equal("10001", store.Saved.Issues[1].TypeId);
        Assert.Equal("https://example.org/bob.png", store.Saved.Issues[1].AssigneeAvatarUrl);
        string json = JsonSerializer.Serialize(store.Saved);
        Assert.DoesNotContain("AccountType", json);
        Assert.DoesNotContain("bob.png", json);
        Assert.DoesNotContain("owner.png", json);
        Assert.DoesNotContain("avatar.png", json);
        Assert.DoesNotContain("WorklogBody", json);
        Assert.DoesNotContain("PlainBody", json);
        Assert.Equal("bob", task.Entries[1].AuthorId);
        Assert.Equal(7, task.Created.Hour);
        Assert.Equal(TimeSpan.Zero, task.Created.Offset);
        Assert.Null(task.Resolved);
        Assert.False(task.ByStatus);
        Assert.True(store.Saved.Issues[1].ByStatus);
        Assert.Empty(store.Saved.Issues[1].Entries);
        Assert.Equal(2, queue.Current().Count);
        Assert.Equal("/rest/api/3/myself", handler.Paths[0]);
        Assert.Contains("/rest/api/3/project/search?startAt=0", handler.Paths[1]);
        Assert.Contains("/rest/api/3/project/search?startAt=1", handler.Paths[2]);
        Assert.Equal("/rest/api/3/users/search?startAt=0&maxResults=100", handler.Paths[3]);
        Assert.Equal("/rest/api/3/users/search?startAt=2&maxResults=100", handler.Paths[4]);
        Assert.Equal("/rest/api/3/users/search?startAt=3&maxResults=100", handler.Paths[5]);
        Assert.DoesNotContain("project in", Uri.UnescapeDataString(handler.Paths[6]), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/rest/api/3/issue/101/worklog?startAt=1", handler.Paths[7]);
        Assert.EndsWith("issue/101/changelog?startAt=0&maxResults=100", handler.Paths[8]);
        Assert.Contains("nextPageToken=a%2Bb", handler.Paths[9]);
        Assert.EndsWith("issue/102/changelog?startAt=0&maxResults=100", handler.Paths[10]);
        Assert.NotNull(store.Saved.Projects);
        Assert.Equal(2, store.Saved.Projects.Count);
        Assert.Equal(new JiraProject("8", "XYZ", "Без задач"), store.Saved.Projects[1]);
        string text = Assert.Single(events.Messages);
        Assert.Contains("Администратор", text);
        Assert.DoesNotContain("Анна", text);
        Assert.DoesNotContain("WorklogBody", text);
        Assert.DoesNotContain("ABC-1", text);
    }

    /// <summary>Первый вход наполняет только справочник, в том числе пустой. Повторный читает кэш.</summary>
    [Theory]
    [InlineData(PROJECTS, 1)]
    [InlineData("""{"startAt":0,"isLast":true,"total":0,"values":[]}""", 0)]
    public async Task LoadsCatalogOnceWithoutReplacingReport(string projectPage, int count)
    {
        // Arrange
        using Replies handler = new(PROFILE, projectPage);
        using HttpClient http = new(handler);
        JiraReader source = Reader(http);
        DateTimeOffset previous = new(2026, 3, 5, 0, 0, 0, TimeSpan.Zero);
        ReportStoreStub store = new() { Saved = new Report(source.Site, previous, [], null) };
        SyncQueue queue = new();
        Dashboard dashboard = new(store, source, queue);
        ClaimsPrincipal admin = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "bootstrap")], "cookie"));
        SyncService service = new(source, store, store, new ScheduleStub(), queue, TimeProvider.System, new Events());
        CancellationToken ct = TestContext.Current.CancellationToken;

        // Act
        ServiceResult<Report> first = await dashboard.ReadAsync(admin, ct);
        SyncState pending = queue.Current();
        await dashboard.ReadAsync(admin, ct);
        if (pending.Running)
        {
            bool projectsOnly = await queue.WaitAsync(ct);
            await service.RunAsync(ct, projectsOnly);
            queue.Complete(null);
        }

        ServiceResult<Report> next = await dashboard.ReadAsync(admin, ct);

        // Assert
        Assert.Null(first.Data?.Projects);
        Assert.True(pending.ProjectsOnly);
        Assert.NotNull(next.Data?.Projects);
        Assert.Equal(count, next.Data.Projects.Count);
        Assert.Equal(previous, next.Data.Updated);
        Assert.False(queue.Current().Running);
        Assert.Equal(2, handler.Paths.Count);
        Assert.Contains("/project/search?", handler.Paths[1]);
    }

    /// <summary>Повтор и пропуск страниц не заменяют уже сохранённые данные.</summary>
    [Theory]
    [InlineData("""{"startAt":1,"total":2,"isLast":true,"values":[]}""")]
    [InlineData("""{"startAt":0,"total":2,"isLast":false,"values":[]}""", 9)]
    [InlineData("""{"startAt":1,"total":2,"isLast":true,"values":[{"id":"7","key":"XYZ","name":"Дубль"}]}""")]
    [InlineData("""{"startAt":1,"total":2,"isLast":true,"values":[{"id":"8","key":"ABC","name":"Дубль"}]}""")]
    public async Task RejectsIncompleteProjectCatalog(string lastPage, int requests = 3)
    {
        // Arrange
        using Replies handler = new(PROFILE, FIRST_PROJECT, lastPage, FIRST_PROJECT, lastPage,
            FIRST_PROJECT, lastPage, FIRST_PROJECT, lastPage);
        using HttpClient http = new(handler);
        JiraReader source = Reader(http);
        Report previous = new(source.Site, null, [], [new JiraProject("10", "OLD", "До обновления")]);
        ReportStoreStub store = new() { Saved = previous };
        Events events = new();
        SyncService service = new(source, store, store, new ScheduleStub(), new SyncQueue(), TimeProvider.System, events);

        // Act
        Exception? error = await Record.ExceptionAsync(() => service.RunAsync(TestContext.Current.CancellationToken));

        // Assert
        Assert.IsType<InvalidDataException>(error);
        Assert.Equal(requests, handler.Paths.Count);
        Assert.Same(previous, store.Saved);
        Assert.Empty(events.Messages);
    }

    /// <summary>Ошибки справочника не заменяют предыдущий отчёт частичной выдачей.</summary>
    [Theory]
    [InlineData("[]", "[]")]
    [InlineData(USERS, USERS)]
    [InlineData(USERS, """[{"displayName":"Нет ID"}]""")]
    public async Task RejectsInvalidUsers(string first, string next)
    {
        // Arrange
        using Replies handler = new(PROFILE, PROJECTS, first, next, "[]", LAST);
        using HttpClient http = new(handler);
        JiraReader source = Reader(http);
        Report previous = new(source.Site, null, [], []);
        ReportStoreStub store = new() { Saved = previous };
        SyncService service = new(source, store, store, new ScheduleStub(), new SyncQueue(), TimeProvider.System, new Events());

        // Act
        Exception? error = await Record.ExceptionAsync(() => service.RunAsync(TestContext.Current.CancellationToken));

        // Assert
        Assert.IsType<InvalidDataException>(error);
        Assert.Same(previous, store.Saved);
        Assert.Empty(store.Users);
        Assert.DoesNotContain(handler.Paths, path => path.Contains("search/jql"));
    }

    /// <summary>При разрыве пагинации нельзя публиковать частичные данные или писать об успехе.</summary>
    [Theory]
    [InlineData("""{"startAt":1,"total":2,"worklogs":[]}""")]
    [InlineData("""{"startAt":0,"total":2,"worklogs":[]}""", 15)]
    [InlineData("""{"startAt":1,"total":3,"worklogs":[]}""", 15)]
    [InlineData("""{"startAt":1,"total":2,"worklogs":[{"id":"1","timeSpentSeconds":600}]}""")]
    public async Task RejectsInconsistentWorklogs(string badPage, int requests = 6)
    {
        // Arrange
        const string shifted = """{"startAt":1,"total":1,"worklogs":[]}""";
        using Replies handler = new(PROFILE, PROJECTS, USERS, "[]", PAGE, badPage, shifted, shifted, shifted,
            """{"issues":[],"isLast":true}""", """{"id":"101","key":"ABC-1","fields":{}}""",
            shifted, shifted, shifted, shifted);
        using HttpClient http = new(handler);
        ReportStoreStub store = new();
        Events events = new();
        SyncService service = new(Reader(http), store, store, new ScheduleStub(), new SyncQueue(), TimeProvider.System, events);

        // Act
        Exception? error = await Record.ExceptionAsync(() => service.RunAsync(TestContext.Current.CancellationToken));

        // Assert
        Assert.IsType<InvalidDataException>(error);
        Assert.Equal(requests, handler.Paths.Count);
        Assert.Null(store.Saved);
        Assert.Empty(events.Messages);
    }

    /// <summary>Ошибка фиксации не даёт ложного успешного события.</summary>
    [Fact]
    public async Task SuppressesSuccessOnWriteFailure()
    {
        // Arrange
        using Replies handler = new(PROFILE, PROJECTS, USERS, "[]", LAST, ImageClient.NO_CHANGES);
        using HttpClient http = new(handler);
        Events events = new();
        ReportStoreStub store = new() { Reject = true };
        SyncService service = new(Reader(http), store, store, new ScheduleStub(), new SyncQueue(), TimeProvider.System, events);

        // Act
        Exception? error = await Record.ExceptionAsync(() => service.RunAsync(TestContext.Current.CancellationToken));

        // Assert
        Assert.IsType<IOException>(error);
        Assert.Empty(events.Messages);
    }

    /// <summary>Анонимный пользователь не читает данные и не запускает обмен.</summary>
    [Fact]
    public async Task RequiresAdminForAllReportOperations()
    {
        // Arrange
        using Replies handler = new();
        using HttpClient http = new(handler);
        ClaimsPrincipal visitor = new(new ClaimsIdentity());
        SyncQueue queue = new();
        Dashboard dashboard = new(new ReportStoreStub(), Reader(http), queue);

        // Act
        ServiceResult<Report> report = await dashboard.ReadAsync(visitor, TestContext.Current.CancellationToken);
        ServiceResult<SyncState> started = dashboard.Start(visitor);
        ServiceResult<SyncState> state = dashboard.Status(visitor);

        // Assert
        Assert.Equal(ServiceError.Unauthorized, report.Error);
        Assert.Equal(ServiceError.Unauthorized, started.Error);
        Assert.Equal(ServiceError.Unauthorized, state.Error);
        Assert.False(queue.Current().Running);
        Assert.Empty(handler.Paths);
    }

    /// <summary>Не допускает параллельной замены снимка и восстанавливает очередь после ошибки.</summary>
    [Fact]
    public async Task SerializesRefreshes()
    {
        // Arrange
        SyncQueue queue = new();
        queue.Start();
        await queue.WaitAsync(TestContext.Current.CancellationToken);

        // Act
        ServiceResult<SyncState> duplicate = queue.Start();
        queue.Complete("Ошибка");
        ServiceResult<SyncState> retry = queue.Start();

        // Assert
        Assert.Equal(ServiceError.Busy, duplicate.Error);
        Assert.True(retry.Data?.Running);
        Assert.Null(retry.Data?.Error);
    }

    /// <summary>Приватные данные загружаются только для администратора. Отсутствие изображения тоже кэшируется.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CachesAvatarAndProtectsImage(bool available)
    {
        // Arrange
        using Replies handler = new();
        using HttpClient http = new(handler);
        AvatarStoreStub store = new(available);
        DetailsService service = new(Reader(http), store, store, TimeProvider.System);
        ClaimsPrincipal admin = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "bootstrap")], "cookie"));
        ClaimsPrincipal guest = new();
        CancellationToken ct = TestContext.Current.CancellationToken;

        // Act
        Avatar? hidden = await service.AvatarAsync(guest, "anna", ct);
        Avatar? first = await service.AvatarAsync(admin, "anna", ct);
        Avatar? cached = await service.AvatarAsync(admin, "anna", ct);

        // Assert
        Assert.Null(hidden);
        Assert.Equal(available, first is not null);
        Assert.Same(first, cached);
        Assert.Equal(1, store.Downloads);
        Assert.Equal(2, store.Lookups);
        Assert.Empty(handler.Paths);
    }

    /// <summary>Проверяет ограничения источника аватара без реального запроса.</summary>
    [Theory]
    [InlineData("https://example.atlassian.net/avatar", true)]
    [InlineData("https://avatar-management--avatars.eu-west-1.prod.public.atl-paas.net/123", true)]
    [InlineData("https://example.atlassian.net.invalid/avatar", false)]
    [InlineData("http://example.atlassian.net/avatar", false)]
    [InlineData("https://other.atlassian.net/avatar", false)]
    public void ChecksAvatarOrigin(string url, bool expected)
    {
        // Arrange
        Uri site = new("https://example.atlassian.net");

        // Act
        bool allowed = AvatarReader.Allowed(new Uri(url), site);

        // Assert
        Assert.Equal(expected, allowed);
    }

    /// <summary>Создаёт реальный адаптер поверх изолированной очереди ответов.</summary>
    private static JiraReader Reader(HttpClient http)
    {
        JiraOptions options = new() { Site = "https://example.atlassian.net" };
        http.BaseAddress = options.ApiBase();
        HttpApiClient api = new(http, NullLogger<HttpApiClient>.Instance);
        return new JiraReader(api, Options.Create(options));
    }

    /// <summary>Заменяет весь сетевой транспорт.</summary>
    private class Replies(params string[] values) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string body = values[Paths.Count];
            Paths.Add(request.RequestUri!.PathAndQuery);
            HttpResponseMessage response = new(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
                RequestMessage = request
            };

            return Task.FromResult(response);
        }
    }

    /// <summary>Перехватывает текст событий для проверки утечек и ложных успехов.</summary>
    private class Events : ILogger<SyncService>
    {
        public List<string> Messages { get; } = [];

        /// <inheritdoc />
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            return null;
        }

        /// <inheritdoc />
        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        /// <inheritdoc />
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }
}
