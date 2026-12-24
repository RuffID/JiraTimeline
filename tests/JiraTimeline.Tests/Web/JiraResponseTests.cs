using System.Net;
using System.Text;
using System.Text.Json;
using HttpClientLibrary.Abstractions;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Infrastructure.Jira;
using JiraTimeline.Pages;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace JiraTimeline.Tests.Web;

/// <summary>Проверяет реакцию приложения на неполные данные Jira и сбои транспорта.</summary>
public class JiraResponseTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    /// <summary>При полном поиске дата решения зависит от категории, а не от названия статуса.</summary>
    [Fact]
    public async Task ReadsAllCategoriesAndKeepsDistinctStatusIds()
    {
        // Arrange
        const string page = """
            {"issues":[
              {"id":"1","key":"P-1","fields":{"summary":"New","project":{"key":"P"},"issuetype":{"name":"Task"},
               "comment":{"startAt":0,"total":0,"comments":[]},
               "status":{"id":"11","name":"Same","statusCategory":{"key":"new"}},"created":"2026-03-01T00:00:00Z",
               "worklog":{"startAt":0,"total":0,"worklogs":[]}}},
              {"id":"2","key":"P-2","fields":{"summary":"Closed","project":{"key":"P"},"issuetype":{"name":"Task"},
               "comment":{"startAt":0,"total":0,"comments":[]},
               "status":{"id":"12","name":"Same","statusCategory":{"key":"done"}},"created":"2026-03-01T00:00:00Z",
               "statuscategorychangedate":"2026-03-02T00:00:00Z","worklog":{"startAt":0,"total":0,"worklogs":[]}}}
            ],"isLast":true}
            """;
        await using PageServices setup = new(transport: JsonTransport(page));
        IJiraSource jira = setup.Services.GetRequiredService<IJiraSource>();

        // Act
        List<Issue> tasks = [];
        await foreach (Issue issue in jira.ReadAsync(_ct))
        {
            tasks.Add(issue);
        }

        // Assert
        Assert.Equal(3, setup.Transport.Paths.Count);
        Assert.All(tasks, task => Assert.Empty(task.History!.Changes));
        string url = Uri.UnescapeDataString(setup.Transport.Paths[0]);
        Assert.Contains("jql=created <= now() ORDER BY created ASC, key ASC", url);
        Assert.Equal(["11", "12"], tasks.Select(issue => issue.StatusId));
        Assert.Null(tasks[0].Resolved);
        Assert.False(tasks[0].ByStatus);
        Assert.Equal(new DateTimeOffset(2026, 3, 2, 0, 0, 0, TimeSpan.Zero), tasks[1].Resolved);
        Assert.True(tasks[1].ByStatus);
    }

    /// <summary>Проверяет остановку при пропаже или повторе курсора и при неверных датах.</summary>
    [Theory]
    [InlineData("""{"issues":[],"isLast":false}""", 1, "Нет курсора")]
    [InlineData("""{"issues":[],"nextPageToken":"a+b"}""", 2, "Повтор курсора")]
    [InlineData("""
        {"issues":[{"id":"101","key":"P-1","fields":{"created":"2026-03-10T00:00:00Z","resolutiondate":"2026-03-01T00:00:00Z",
        "status":{"name":"Done","statusCategory":{"key":"done"}},
        "worklog":{"startAt":0,"total":0,"worklogs":[]}}}]}
        """, 1, "раньше создания")]
    public async Task RejectsBrokenSearch(string body, int requests, string reason)
    {
        // Arrange
        await using PageServices setup = new(transport: JsonTransport(body));
        IJiraSource jira = setup.Services.GetRequiredService<IJiraSource>();

        // Act
        Exception? error = await Record.ExceptionAsync(async () =>
        {
            await foreach (Issue issue in jira.ReadAsync(_ct))
            {
                Assert.Fail($"Получена неожиданная задача {issue.Key}.");
            }
        });

        // Assert
        Assert.Contains(reason, Assert.IsType<InvalidDataException>(error).Message);
        Assert.Equal(requests, setup.Transport.Paths.Count);
        Assert.StartsWith("/rest/api/3/search/jql?", setup.Transport.Paths[0]);
    }

    /// <summary>Неполная страница не должна попадать в браузер и изменять справочник пользователей.</summary>
    [Theory]
    [InlineData("""{"startAt":1,"total":2,"comments":[]}""")]
    [InlineData("""{"startAt":0,"total":1,"comments":[]}""")]
    [InlineData("""{"startAt":0,"total":1,"comments":[{"id":""}]}""")]
    [InlineData("""
        {"startAt":0,"total":2,"comments":[{"id":"7","author":{"accountId":"u","displayName":"Alex"},
        "created":"2026-01-01T00:00:00Z"},{"id":"7"}]}
        """)]
    public async Task RejectsInvalidDiscussionBeforeSavingAuthors(string body)
    {
        // Arrange
        await using PageServices setup = new(transport: JsonTransport(body));
        IndexModel page = setup.Page<IndexModel>();

        // Act
        JsonResult result = await page.OnGetCommentsAsync("ABC-1", 0, _ct);

        // Assert
        Assert.Equal(502, result.StatusCode);
        Assert.Empty(setup.Details.Authors);
        Assert.Equal("/rest/api/3/issue/ABC-1/comment?startAt=0&maxResults=20&orderBy=-created",
            Assert.Single(setup.Transport.Paths));
    }

    /// <summary>Проверяет отсутствие повторного запроса при недоступном справочнике цветов.</summary>
    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task OptionalPriorityColorsDoNotBlockImport(HttpStatusCode status)
    {
        // Arrange
        await using PageServices setup = new(transport: new ImageClient { Status = status });
        PriorityPalette palette = new(setup.Services.GetRequiredService<IHttpApiClient>());
        JsonElement fields = JsonSerializer.SerializeToElement(new { priority = new { id = "11" } });

        // Act
        string? first = await palette.FindAsync(fields, _ct);
        string? second = await palette.FindAsync(fields, _ct);

        // Assert
        Assert.Null(first);
        Assert.Null(second);
        Assert.Equal("/rest/api/3/priority/search?startAt=0&maxResults=100", Assert.Single(setup.Transport.Paths));
    }

    /// <summary>Смещение страницы приоритетов должно продвигаться и совпадать с запрошенным.</summary>
    [Theory]
    [InlineData("""{"startAt":10,"values":[],"isLast":true}""", 4)]
    [InlineData("""{"startAt":0,"values":[],"isLast":false}""", 1)]
    public async Task RejectsUnstablePriorityPages(string body, int requests)
    {
        // Arrange
        await using PageServices setup = new(transport: JsonTransport(body));
        PriorityPalette palette = new(setup.Services.GetRequiredService<IHttpApiClient>());
        JsonElement fields = JsonSerializer.SerializeToElement(new { priority = new { id = "11" } });

        // Act
        Exception? error = await Record.ExceptionAsync(() => palette.FindAsync(fields, _ct));

        // Assert
        Assert.IsType<InvalidDataException>(error);
        Assert.Equal(requests, setup.Transport.Paths.Count);
        Assert.All(setup.Transport.Paths, path => Assert.EndsWith("priority/search?startAt=0&maxResults=100", path));
    }

    /// <summary>Отмена вызывающего кода не подменяется ошибкой Jira или отсутствующей картинкой.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PropagatesCallerCancellation(bool image)
    {
        // Arrange
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(_ct);
        ImageClient transport = new()
        {
            Reply = (_, token) =>
            {
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();

                throw new InvalidOperationException("Токен запроса не связан с отменой.");
            }
        };
        await using PageServices setup = new(transport: transport);
        IndexModel page = setup.Page<IndexModel>();

        // Act
        Exception? error = await Record.ExceptionAsync(async () =>
        {
            if (image)
            {
                await page.OnGetTypeIconAsync("10001", cancellation.Token);
            }
            else
            {
                await page.OnGetCommentsAsync("ABC-1", 0, cancellation.Token);
            }
        });

        // Assert
        Assert.IsAssignableFrom<OperationCanceledException>(error);
        Assert.Single(transport.Paths);
        Assert.Empty(setup.Details.Authors);
    }

    /// <summary>Временная ошибка загрузки картинки не создаёт запись кэша.</summary>
    [Fact]
    public async Task RetriesUnavailableIcon()
    {
        // Arrange
        ImageClient transport = new() { Reply = (_, _) => throw new HttpRequestException("offline") };
        await using PageServices setup = new(transport: transport);
        IndexModel page = setup.Page<IndexModel>();

        // Act
        IActionResult first = await page.OnGetTypeIconAsync("10001", _ct);
        IActionResult retry = await page.OnGetTypeIconAsync("10001", _ct);

        // Assert
        Assert.IsType<NotFoundResult>(first);
        Assert.IsType<NotFoundResult>(retry);
        Assert.Equal(2, transport.Paths.Count);
        Assert.Equal(transport.Paths[0], transport.Paths[1]);
    }

    /// <summary>Редирект за пределы разрешённых адресов блокируется до следующего запроса.</summary>
    [Fact]
    public async Task StopsAvatarRedirectToAnotherSite()
    {
        // Arrange
        ImageClient transport = new()
        {
            Reply = (_, _) => new HttpResponseMessage(HttpStatusCode.Redirect)
            {
                Headers = { Location = new Uri("https://other.invalid/private") }
            }
        };
        await using PageServices setup = new(transport: transport);
        IAvatarReader reader = setup.Services.GetRequiredService<IAvatarReader>();

        // Act
        AvatarDownload result = await reader.LoadAsync("/avatar", _ct);

        // Assert
        Assert.Null(result.Image);
        Assert.True(result.Retry);
        Assert.Equal("/avatar", Assert.Single(transport.Paths));
    }

    /// <summary>Изменённый идентификатор списания не позволяет записать чужой комментарий.</summary>
    [Fact]
    public async Task RejectsCommentForAnotherEntry()
    {
        // Arrange
        const string BODY = """{"id":"2","comment":"foreign"}""";
        await using PageServices setup = new(transport: JsonTransport(BODY));
        IndexModel page = setup.Page<IndexModel>();

        // Act
        JsonResult result = await page.OnPostRefreshCommentAsync("ABC-1", "1", _ct);

        // Assert
        Assert.Equal(502, result.StatusCode);
        Assert.Equal(0, setup.Details.Writes);
    }

    /// <summary>Исчезнувшее во время запроса списание не восстанавливается из устаревшего ответа.</summary>
    [Fact]
    public async Task RemovedWorklogCannotBeRefreshed()
    {
        // Arrange
        DiscussionStoreStub? store = null;
        ImageClient transport = new()
        {
            Reply = (request, _) =>
            {
                ArgumentNullException.ThrowIfNull(store);
                store.Removed = true;

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = new StringContent("""{"id":"1","comment":"new"}""", Encoding.UTF8, "application/json")
                };
            }
        };
        await using PageServices setup = new(transport: transport);
        store = setup.Details;
        IndexModel page = setup.Page<IndexModel>();

        // Act
        JsonResult result = await page.OnPostRefreshCommentAsync("ABC-1", "1", _ct);

        // Assert
        Assert.Equal(404, result.StatusCode);
        Assert.True(store.Removed);
        Assert.Equal(0, store.Writes);
    }

    /// <summary>Проверяет список, переносы, пустой узел и отклонение небезопасной разметки ссылки.</summary>
    [Fact]
    public void ReadsStructuredCommentAsText()
    {
        // Arrange
        const string BODY = """
            {"comment":{"type":"doc","content":[null,{"type":"listItem","content":[
                {"type":"text","text":"First","marks":[{"type":"link","attrs":{"href":"file:///local"}}]},
                {"type":"hardBreak"},{"type":"text","text":"Second"}]}]}}
            """;
        using JsonDocument document = JsonDocument.Parse(BODY);

        // Act
        string? text = WorklogText.Read(document.RootElement);

        // Assert
        Assert.Equal("• First" + Environment.NewLine + "Second", text);
    }

    /// <summary>Проверяет распознавание форматов по байтам при отсутствии конкретного типа ответа.</summary>
    [Theory]
    [InlineData("FFD8FF", "image/jpeg")]
    [InlineData("474946383961", "image/gif")]
    [InlineData("524946460000000057454250", "image/webp")]
    [InlineData("000000006674797061766966", "image/avif")]
    public async Task RecognizesBinaryImages(string hex, string mediaType)
    {
        // Arrange
        byte[] bytes = Convert.FromHexString(hex);
        ImageClient transport = new()
        {
            Reply = (_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
        };
        await using PageServices setup = new(transport: transport);
        IndexModel page = setup.Page<IndexModel>();

        // Act
        IActionResult result = await page.OnGetProjectIconAsync("EMPTY", _ct);

        // Assert
        FileContentResult image = Assert.IsType<FileContentResult>(result);
        Assert.Equal(mediaType, image.ContentType);
        Assert.Equal(bytes, image.FileContents);
    }

    /// <summary>Файл с нечисловым ID не вызывает дополнительного запроса содержимого.</summary>
    [Fact]
    public async Task RejectsInvalidAttachmentIdentifier()
    {
        // Arrange
        const string BODY = """
            {"fields":{"attachment":[{"id":"../x","filename":"img.png","mimeType":"image/png","size":100}]}}
            """;
        await using PageServices setup = new(transport: JsonTransport(BODY));
        IndexModel page = setup.Page<IndexModel>();

        // Act
        IActionResult result = await page.OnGetAttachmentAsync("ABC-1", "img.png", _ct);

        // Assert
        Assert.IsType<NotFoundResult>(result);
        Assert.Single(setup.Transport.Paths);
    }

    /// <summary>Слишком большая иконка не попадает в кэш и не передаётся клиенту.</summary>
    [Fact]
    public async Task RejectsOversizedIcon()
    {
        // Arrange
        byte[] bytes = new byte[256 * 1024 + 1];
        byte[] signature = [137, 80, 78, 71, 13, 10, 26, 10];
        signature.CopyTo(bytes, 0);
        await using PageServices setup = new(transport: new ImageClient { Bytes = bytes });
        IndexModel page = setup.Page<IndexModel>();

        // Act
        IActionResult result = await page.OnGetTypeIconAsync("10001", _ct);

        // Assert
        Assert.IsType<NotFoundResult>(result);
        Assert.Equal(0, Assert.IsType<IconStoreStub>(setup.Services.GetRequiredService<IIconStore>()).Count);
    }

    /// <summary>Возвращает предопределённый ответ реальному HTTP-адаптеру.</summary>
    private static ImageClient JsonTransport(string body)
    {
        return new ImageClient
        {
            Reply = (request, _) => new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(request.RequestUri!.AbsolutePath.EndsWith("/changelog", StringComparison.Ordinal)
                    ? ImageClient.NO_CHANGES : body, Encoding.UTF8, "application/json")
            }
        };
    }
}
