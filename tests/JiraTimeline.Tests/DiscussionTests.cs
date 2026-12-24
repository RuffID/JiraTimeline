using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using HttpClientLibrary.Clients;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Infrastructure.Jira;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace JiraTimeline.Tests;

/// <summary>Проверяет точечные запросы на очереди ответов без обращения к Jira и PostgreSQL.</summary>
public class DiscussionTests
{
    private static readonly ClaimsPrincipal Admin = new(new ClaimsIdentity(
        [new Claim(ClaimTypes.NameIdentifier, "bootstrap")], "cookie"));

    /// <summary>При короткой странице клиент использует фактическое смещение, комментарий читается как текст.</summary>
    [Fact]
    public async Task ReadsOnlyRequestedPage()
    {
        // Arrange
        using Replies replies = new("""
            {"startAt":3,"total":8,"comments":[{"id":"11","author":{"displayName":"Анна"},
            "created":"2026-03-19T13:40:00.000+0300","updated":"2026-03-19T14:40:00.000+0300",
            "body":{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"Текст"}]}]}}]}
            """);
        using HttpClient http = Client(replies);
        DiscussionService service = Service(http, new DiscussionStoreStub());

        // Act
        var result = await service.ListAsync(Admin, "ABC-1", 3, true, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("/rest/api/3/issue/ABC-1/comment?startAt=3&maxResults=20&orderBy=-created", Assert.Single(replies.Paths));
        Assert.NotNull(result.Data);
        Assert.Equal(8, result.Data.Value.Total);
        Assert.Equal(3, result.Data.Value.Start);
        IssueComment item = Assert.Single(result.Data.Value.Comments);
        Assert.Equal("Анна", item.Author);
        Assert.Null(item.AuthorId);
        Assert.Equal("Текст", item.Text);
        Assert.Equal(10, item.Created.Hour);
        Assert.Equal(11, item.Updated?.Hour);
    }

    /// <summary>Сохраняет автора обсуждения и читает картинку из общего хранилища в следующем запросе.</summary>
    [Fact]
    public async Task SortsWholeDiscussionAndResolvesCommentOnlyAvatarWithoutPublishingUrl()
    {
        // Arrange
        using Replies replies = new("""
            {"startAt":20,"total":21,"comments":[{"id":"72","author":{"displayName":"Анна","accountId":"anna",
            "avatarUrls":{"48x48":"https://example.atlassian.net/secure/anna.png"}},
            "created":"2026-03-19T13:40:00Z","body":"Ответ"}]}
            """);
        using HttpClient http = Client(replies);
        DiscussionStoreStub store = new();
        DiscussionService service = Service(http, store);
        HttpApiClient api = new(http, NullLogger<HttpApiClient>.Instance);
        JiraReader source = new(api, Options.Create(new JiraOptions { Site = "https://example.atlassian.net" }));
        AvatarStoreStub reader = new(true);
        DetailsService details = new(source, store, reader, TimeProvider.System);
        CancellationToken ct = TestContext.Current.CancellationToken;

        // Act
        var result = await service.ListAsync(Admin, "ABC-1", 20, false, ct);

        // Assert
        Assert.Equal("Анна", Assert.Single(store.Authors).DisplayName);
        Assert.Equal(0, reader.Downloads);

        // Act
        Avatar? first = await details.AvatarAsync(Admin, "anna", ct);
        DetailsService next = new(source, store, reader, TimeProvider.System);
        Avatar? cached = await next.AvatarAsync(Admin, "anna", ct);
        Avatar? unknown = await details.AvatarAsync(Admin, "unknown", ct);

        // Assert
        Assert.Equal("/rest/api/3/issue/ABC-1/comment?startAt=20&maxResults=20&orderBy=created", Assert.Single(replies.Paths));
        Assert.NotNull(result.Data);
        Assert.Equal("anna", Assert.Single(result.Data.Value.Comments).AuthorId);
        Assert.DoesNotContain("anna.png", JsonSerializer.Serialize(result.Data));
        Assert.NotNull(first);
        Assert.Same(first, cached);
        Assert.Null(unknown);
        Assert.Equal(1, reader.Downloads);
    }

    /// <summary>Повторные комментарии одного автора без аватара дают один профиль с последним именем.</summary>
    [Fact]
    public async Task StoresCommentAuthorOnceWithoutAvatar()
    {
        // Arrange
        using Replies replies = new("""
            {"startAt":0,"total":3,"comments":[
              {"id":"3","author":{"accountId":"only","accountType":"app","displayName":"Иван"},"created":"2026-03-19T13:40:00Z"},
              {"id":"2","author":{"accountId":"only","displayName":"И."},"created":"2026-03-19T12:40:00Z"},
              {"id":"1","author":{"displayName":"Гость"},"created":"2026-03-19T11:40:00Z"}]}
            """);
        using HttpClient http = Client(replies);
        DiscussionStoreStub store = new();
        DiscussionService service = Service(http, store);

        // Act
        var result = await service.ListAsync(Admin, "ABC-1", 0, true, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(result.Data);
        Assert.Equal(new JiraUser("only", "Иван", null, AccountType: "app"), Assert.Single(store.Authors));
        Assert.DoesNotContain("AccountType", JsonSerializer.Serialize(result.Data));
    }

    /// <summary>Закрывает доступ гостям и не делает запросов вне текущего отчёта.</summary>
    [Fact]
    public async Task ChecksAccessBeforeNetwork()
    {
        // Arrange
        using Replies replies = new();
        using HttpClient http = Client(replies);
        DiscussionService service = Service(http, new DiscussionStoreStub());
        CancellationToken ct = TestContext.Current.CancellationToken;
        ClaimsPrincipal guest = new();

        // Act
        var denied = await service.ListAsync(guest, "ABC-1", 0, true, ct);
        var write = await service.WorklogAsync(guest, "ABC-1", "1", true, ct);
        var missing = await service.ListAsync(Admin, "OTHER-1", 0, true, ct);
        var entry = await service.WorklogAsync(Admin, "ABC-1", "2", true, ct);

        // Assert
        Assert.Equal(ServiceError.Unauthorized, denied.Error);
        Assert.Equal(ServiceError.Unauthorized, write.Error);
        Assert.Equal(ServiceError.MissingIssue, missing.Error);
        Assert.Equal(ServiceError.MissingEntry, entry.Error);
        Assert.Empty(replies.Paths);
    }

    /// <summary>Сохраняет правки и очистку текста, отклоняет несовпадающий номер и запоздалый результат.</summary>
    [Theory]
    [InlineData("{\"id\":\"1\",\"comment\":\"Новый\"}", false, "Новый", false)]
    [InlineData("{\"id\":\"1\"}", false, "", false)]
    [InlineData("{\"id\":\"1\",\"comment\":\"Новый\"}", true, "Другой запрос", false)]
    [InlineData("{\"id\":\"2\"}", false, "Старый", true)]
    public async Task RefreshesSingleComment(string response, bool concurrent, string expected, bool failed)
    {
        // Arrange
        using Replies replies = new(response);
        using HttpClient http = Client(replies);
        DiscussionStoreStub store = new() { Concurrent = concurrent, Worklog = new("Старый", DateTimeOffset.UnixEpoch) };
        DiscussionService service = Service(http, store);

        // Act
        var result = await service.WorklogAsync(Admin, "ABC-1", "1", true, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("/rest/api/3/issue/ABC-1/worklog/1", Assert.Single(replies.Paths));
        Assert.Equal(expected, store.Worklog.Value);
        if (failed)
        {
            Assert.Equal(ServiceError.DiscussionUnavailable, result.Error);
        }
        else
        {
            Assert.Equal(expected, result.Data?.Value);
        }
    }

    /// <summary>Даже для одинаковых названий загружается одна палитра по id на весь импорт.</summary>
    [Fact]
    public async Task ResolvesPriorityColorsByIdAcrossPages()
    {
        // Arrange
        using Replies replies = new(
            """{"startAt":0,"isLast":false,"values":[{"id":"5","statusColor":"invalid"}]}""",
            """{"startAt":1,"isLast":true,"values":[{"id":"9","statusColor":"#a83E55"}]}""");
        using HttpClient http = Client(replies);
        PriorityPalette palette = new(new HttpApiClient(http, NullLogger<HttpApiClient>.Instance));
        CancellationToken ct = TestContext.Current.CancellationToken;
        using JsonDocument fields = JsonDocument.Parse("""[{"priority":{"id":"9"}},{"priority":{"id":"5"}}]""");

        // Act
        string? found = await palette.FindAsync(fields.RootElement[0], ct);
        string? invalid = await palette.FindAsync(fields.RootElement[1], ct);

        // Assert
        Assert.Equal("#a83E55", found);
        Assert.Null(invalid);
        Assert.Equal(2, replies.Paths.Count);
        Assert.Contains("priority/search?startAt=1", replies.Paths[1]);
    }

    /// <summary>Подставляет обработчик на уровне транспорта.</summary>
    private static HttpClient Client(Replies replies)
    {
        return new HttpClient(replies) { BaseAddress = new Uri("https://example.atlassian.net/rest/api/3/") };
    }

    /// <summary>Создаёт сценарий с тем же адаптером HTTP, что и при работе сайта.</summary>
    private static DiscussionService Service(HttpClient http, DiscussionStoreStub store)
    {
        HttpApiClient api = new(http, NullLogger<HttpApiClient>.Instance);
        JiraReader source = new(api, Options.Create(new JiraOptions { Site = "https://example.atlassian.net" }));
        return new DiscussionService(source, new DiscussionReader(api), store, store, TimeProvider.System,
            NullLogger<DiscussionService>.Instance);
    }

    [Fact]
    public void PreservesLinkTargetsAndMediaNamesInWorklogsAndComments()
    {
        // Arrange
        using JsonDocument doc = JsonDocument.Parse("""
            {"comment":{"type":"doc","content":[
                {"type":"text","text":"Описание","marks":[{"type":"link","attrs":{"href":"https://example.org/info"}}]},
                {"type":"media","attrs":{"type":"file","alt":"Снимок экрана.png"}}]},
             "body":{"type":"text","text":"Текст","marks":[{"type":"link","attrs":{"href":"javascript:alert(1)"}}]}}
            """);

        // Act
        string? note = WorklogText.Read(doc.RootElement);
        string? body = WorklogText.Read(doc.RootElement, "body");

        // Assert
        Assert.Equal("[Описание|https://example.org/info]!Снимок экрана.png!", note);
        Assert.Equal("Текст", body);
    }

    /// <summary>Проверяет повторное чтение в новом сервисе и разделение одинаковых ID.</summary>
    [Fact]
    public async Task LoadsProjectIconByCatalogIdAndKeepsItSeparateFromIssueType()
    {
        // Arrange
        using Replies replies = new();
        using HttpClient http = Client(replies);
        using ImageClient files = new();
        IconStoreStub cache = new();
        ImageService service = Images(http, files, cache);
        CancellationToken ct = TestContext.Current.CancellationToken;

        // Act
        JiraImage? unknown = await service.ProjectIconAsync(Admin, "OTHER", ct);
        JiraImage? project = await service.ProjectIconAsync(Admin, "EMPTY", ct);
        JiraImage? cached = await Images(http, files, cache).ProjectIconAsync(Admin, "EMPTY", ct);
        JiraImage? guest = await service.ProjectIconAsync(new ClaimsPrincipal(), "EMPTY", ct);
        JiraImage? type = await service.TypeIconAsync(Admin, "10001", ct);

        // Assert
        Assert.Null(unknown);
        Assert.NotNull(project);
        Assert.Same(project, cached);
        Assert.Null(guest);
        Assert.NotNull(type);
        Assert.NotSame(project, type);
        Assert.Equal(2, cache.Count);
        Assert.Equal(["/rest/api/3/universal_avatar/view/type/project/owner/10001?size=small&format=png",
            "/rest/api/3/universal_avatar/view/type/issuetype/owner/10001?size=small&format=png"], files.Paths);
        Assert.Empty(replies.Paths);
    }

    /// <summary>Кэширует только иконку, вложение доступно по задаче текущего отчёта.</summary>
    [Fact]
    public async Task LoadsOnlyImagesFromVisibleIssuesAndCachesTypeIcons()
    {
        // Arrange
        using Replies replies = new("""
            {"fields":{"attachment":[{"id":"82","filename":"image.png","mimeType":"image/png","size":8}]}}
            """);
        using HttpClient http = Client(replies);
        using ImageClient files = new();
        IconStoreStub cache = new();
        ImageService service = Images(http, files, cache);
        CancellationToken ct = TestContext.Current.CancellationToken;

        // Act
        JiraImage? guest = await service.AttachmentAsync(new ClaimsPrincipal(), "ABC-1", "image.png", ct);
        JiraImage? other = await service.AttachmentAsync(Admin, "OTHER-1", "image.png", ct);
        JiraImage? unknown = await service.TypeIconAsync(Admin, "555", ct);
        JiraImage? icon = await service.TypeIconAsync(Admin, "10001", ct);
        JiraImage? cached = await service.TypeIconAsync(Admin, "10001", ct);
        JiraImage? image = await service.AttachmentAsync(Admin, "ABC-1", "image.png", ct);

        // Assert
        Assert.Null(guest);
        Assert.Null(other);
        Assert.Null(unknown);
        Assert.NotNull(icon);
        Assert.Same(icon, cached);
        Assert.Equal(1, cache.Count);
        Assert.Equal("image/png", image?.MediaType);
        Assert.Equal("/rest/api/3/issue/ABC-1?fields=attachment", Assert.Single(replies.Paths));
        Assert.Equal(["/rest/api/3/universal_avatar/view/type/issuetype/owner/10001?size=small&format=png",
            "/rest/api/3/attachment/content/82?redirect=false"], files.Paths);
    }

    /// <summary>Устаревший файл сразу доступен, фоновый проход обновляет его отдельно.</summary>
    [Fact]
    public async Task RefreshesIconAfterFifteenMinutes()
    {
        // Arrange
        using Replies replies = new();
        using HttpClient http = Client(replies);
        using ImageClient files = new();
        IconStoreStub cache = new();
        ImageService service = Images(http, files, cache);
        CancellationToken ct = TestContext.Current.CancellationToken;
        JiraImage? first = await service.TypeIconAsync(Admin, "10001", ct);

        // Act
        cache.Now = cache.Now.AddMinutes(14);
        JiraImage? cached = await service.TypeIconAsync(Admin, "10001", ct);

        // Assert
        Assert.NotNull(first);
        Assert.Same(first, cached);
        Assert.Single(files.Paths);

        // Act
        cache.Now = cache.Now.AddMinutes(1);
        JiraImage? stale = await service.TypeIconAsync(Admin, "10001", ct);

        // Assert
        Assert.Same(first, stale);
        Assert.Single(files.Paths);

        // Arrange
        JiraReader source = new(new HttpApiClient(http, NullLogger<HttpApiClient>.Instance),
            Options.Create(new JiraOptions { Site = "https://example.atlassian.net" }));
        ImageIndexStub index = new();
        index.Due.Icons.Add(new IconKey(source.Site, IconKind.IssueType, "10001"));
        index.Due.Icons.Add(new IconKey("other", IconKind.Project, "10001"));
        AvatarStoreStub store = new(false);
        ImageCatalog catalog = new(source, index, service, new DetailsService(source, store, store, cache), cache);

        // Act
        await catalog.RefreshAsync(ct);
        JiraImage? refreshed = await service.TypeIconAsync(Admin, "10001", ct);

        // Assert
        Assert.NotNull(refreshed);
        Assert.NotSame(first, refreshed);
        Assert.Equal(DateTimeOffset.UnixEpoch, index.IconsBefore);
        Assert.Equal(2, files.Paths.Count);
    }

    /// <summary>Запрещает получение неоднозначных или неподходящих вложений.</summary>
    [Theory]
    [InlineData("image/png", 4, "other.png", 1)]
    [InlineData("image/png", 4, "image.png", 2)]
    [InlineData("image/png", 17000000, "image.png", 1)]
    [InlineData("text/html", 4, "image.png", 1)]
    public async Task RejectsUnsafeOrAmbiguousAttachments(string mime, int size, string name, int count)
    {
        // Arrange
        var attachment = new { id = "23", filename = name, mimeType = mime, size };
        var fields = new { attachment = Enumerable.Repeat(attachment, count) };
        using Replies replies = new(JsonSerializer.Serialize(new { fields }));
        using HttpClient http = Client(replies);
        using ImageClient files = new();
        IconStoreStub cache = new();

        // Act
        JiraImage? image = await Images(http, files, cache)
            .AttachmentAsync(Admin, "ABC-1", "image.png", TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(image);
        Assert.Single(replies.Paths);
        Assert.Empty(files.Paths);
    }

    /// <summary>Не записывает в кэш HTML с поддельным типом содержимого.</summary>
    [Fact]
    public async Task RejectsHtmlWithImageContentType()
    {
        // Arrange
        using Replies replies = new();
        using HttpClient http = Client(replies);
        using ImageClient files = new() { Bytes = "<html>"u8.ToArray() };
        IconStoreStub cache = new();

        // Act
        JiraImage? image = await Images(http, files, cache).TypeIconAsync(Admin, "10001", TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(image);
        Assert.Equal(0, cache.Count);
        Assert.Single(files.Paths);
    }

    /// <summary>Создаёт новый сервис с общим для запросов хранилищем и управляемым временем.</summary>
    private static ImageService Images(HttpClient http, ImageClient files, IconStoreStub cache)
    {
        HttpApiClient api = new(http, NullLogger<HttpApiClient>.Instance);
        JiraReader source = new(api, Options.Create(new JiraOptions { Site = "https://example.atlassian.net" }));
        ImageReader reader = new(api, files);

        return new ImageService(source, reader, new DiscussionStoreStub(), cache, cache, NullLogger<ImageService>.Instance);
    }

    /// <summary>Ответы в порядке обращения, без сетевого соединения.</summary>
    private class Replies(params string[] data) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Paths.Add(request.RequestUri!.PathAndQuery);
            HttpResponseMessage response = new(HttpStatusCode.OK)
            {
                Content = new StringContent(data[Paths.Count - 1], Encoding.UTF8, "application/json"),
                RequestMessage = request
            };
            return Task.FromResult(response);
        }
    }
}
