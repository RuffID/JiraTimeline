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
        DiscussionService service = Service(http, new Store());

        // Act
        var result = await service.ListAsync(Admin, "ABC-1", 3, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("/rest/api/3/issue/ABC-1/comment?startAt=3&maxResults=20&orderBy=-created", Assert.Single(replies.Paths));
        Assert.NotNull(result.Data);
        Assert.Equal(8, result.Data.Total);
        Assert.Equal(3, result.Data.Start);
        IssueComment item = Assert.Single(result.Data.Comments);
        Assert.Equal("Анна", item.Author);
        Assert.Equal("Текст", item.Text);
        Assert.Equal(10, item.Created.Hour);
        Assert.Equal(11, item.Updated?.Hour);
    }

    /// <summary>Закрывает доступ гостям и не делает запросов вне текущего отчёта.</summary>
    [Fact]
    public async Task ChecksAccessBeforeNetwork()
    {
        // Arrange
        using Replies replies = new();
        using HttpClient http = Client(replies);
        DiscussionService service = Service(http, new Store());
        CancellationToken ct = TestContext.Current.CancellationToken;
        ClaimsPrincipal guest = new();

        // Act
        var denied = await service.ListAsync(guest, "ABC-1", 0, ct);
        var write = await service.RefreshAsync(guest, "ABC-1", "1", ct);
        var missing = await service.ListAsync(Admin, "OTHER-1", 0, ct);
        var entry = await service.RefreshAsync(Admin, "ABC-1", "2", ct);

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
    [InlineData("{\"id\":\"1\",\"comment\":\"Новый\"}", true, "Из импорта", false)]
    [InlineData("{\"id\":\"2\"}", false, "Старый", true)]
    public async Task RefreshesSingleComment(string response, bool concurrent, string expected, bool failed)
    {
        // Arrange
        using Replies replies = new(response);
        using HttpClient http = Client(replies);
        Store store = new() { Concurrent = concurrent };
        DiscussionService service = Service(http, store);

        // Act
        var result = await service.RefreshAsync(Admin, "ABC-1", "1", TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("/rest/api/3/issue/ABC-1/worklog/1", Assert.Single(replies.Paths));
        Assert.Equal(expected, store.Text);
        if (failed)
        {
            Assert.Equal(ServiceError.DiscussionUnavailable, result.Error);
        }
        else
        {
            Assert.Equal(expected, result.Data);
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
    private static DiscussionService Service(HttpClient http, Store store)
    {
        HttpApiClient api = new(http, NullLogger<HttpApiClient>.Instance);
        JiraReader source = new(api, Options.Create(new JiraOptions { Site = "https://example.atlassian.net" }));
        return new DiscussionService(source, new DiscussionReader(api), store, NullLogger<DiscussionService>.Instance);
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

    /// <summary>Одна запись в памяти с возможностью подменить её между чтением и записью.</summary>
    private class Store : IDetailStore
    {
        public string Text { get; private set; } = "Старый";
        public bool Concurrent { get; init; }

        /// <inheritdoc />
        public Task<bool> HasIssueAsync(string site, string key, CancellationToken ct)
        {
            return Task.FromResult(key == "ABC-1");
        }

        /// <inheritdoc />
        public Task<string?> CommentAsync(string site, string key, string id, CancellationToken ct)
        {
            return Task.FromResult(id == "1" ? Text : null);
        }

        /// <inheritdoc />
        public Task<bool> UpdateCommentAsync(string site, string key, string id, string previous, string text, CancellationToken ct)
        {
            if (Concurrent)
            {
                Text = "Из импорта";
            }
            if (Text != previous)
            {
                return Task.FromResult(false);
            }
            Text = text;
            return Task.FromResult(true);
        }

        /// <inheritdoc />
        public Task<AvatarSource?> FindAsync(string site, string id, CancellationToken ct)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task CacheAsync(string site, string id, string url, Avatar? image, DateTimeOffset now, CancellationToken ct)
        {
            throw new NotSupportedException();
        }
    }
}
