using System.Text.Json;
using JiraTimeline.Application.Models;
using JiraTimeline.Pages;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace JiraTimeline.Tests.Web;

/// <summary>Проверяет доступ, входные параметры и HTTP-ответы прикладных обработчиков отчёта.</summary>
public class PageHandlerTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly DateTimeOffset _start = new(2026, 6, 1, 0, 0, 0, TimeSpan.FromHours(3));

    /// <summary>Проверяет все операции для гостя и пользователя без прав администратора.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("visitor")]
    public async Task DeniesReadsAndCommandsWithoutSideEffects(string? identity)
    {
        // Arrange
        await using PageServices setup = new();
        IndexModel page = setup.Page<IndexModel>(identity);
        Guid version = Guid.NewGuid();

        // Act
        IActionResult initial = page.OnGet();
        JsonElement session = Data(page.OnGetSession());
        JsonResult[] results =
        [
            await page.OnGetReportAsync(_start, _start.AddDays(1), true, 0, version, _ct),
            await page.OnGetCatalogAsync("user", null, 0, version, _ct),
            await page.OnGetStatusAsync(_ct),
            await page.OnGetImageVersionsAsync(_ct),
            await page.OnGetScheduleAsync(_ct),
            await page.OnGetDescriptionAsync("ABC-1", setup.Details.Revision, _ct),
            await page.OnPostScheduleAsync(true, "11:30", _ct),
            await page.OnGetCommentAsync("ABC-1", "1", _ct),
            await page.OnPostRefreshCommentAsync("ABC-1", "1", _ct),
            await page.OnGetCommentsAsync("ABC-1", 0, _ct),
            await page.OnPostRefreshCommentsAsync("ABC-1", 0, true, _ct),
            page.OnPostSync(),
            page.OnPostSync(full: true),
            await page.OnPostRestoreAsync(version, _ct),
            await page.OnPostLogoutAsync()
        ];
        IActionResult[] images =
        [
            await page.OnGetTypeIconAsync("10001", _ct),
            await page.OnGetProjectIconAsync("EMPTY", _ct),
            await page.OnGetAttachmentAsync("ABC-1", "photo.png", _ct),
            await page.OnGetAvatarAsync("u", _ct)
        ];

        // Assert
        Assert.Equal("/Login", Assert.IsType<RedirectToPageResult>(initial).PageName);
        Assert.False(session.GetProperty("authenticated").GetBoolean());
        Assert.Equal(JsonValueKind.Null, session.GetProperty("imageScope").ValueKind);
        Assert.Equal(0, setup.ImageIndex.Reads);
        Assert.All(results, result => Error(result, 401));
        Assert.All(images, image => Assert.IsType<NotFoundResult>(image));
        Assert.Empty(setup.Transport.Paths);
        Assert.Empty(setup.Reports.Reads);
        Assert.Empty(setup.Reports.Searches);
        Assert.False(setup.Queue.Current().Running);
        Assert.False(setup.Schedule.Enabled);
        Assert.Equal(0, setup.Details.Writes);
        Assert.Equal(0, setup.Details.DescriptionReads);
    }

    /// <summary>Проверяет UTC, текущую версию и различие между пустым и отсутствующим справочником.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task FirstPageLoadsMissingCatalogOnce(bool missing, bool all)
    {
        // Arrange
        await using PageServices setup = new();
        IndexModel page = setup.Page<IndexModel>();
        Guid version = Guid.NewGuid();
        Report report = new("https://example.atlassian.net", null, [], []) { Version = version };

        if (missing)
        {
            report = report with { Projects = null };
        }

        setup.Reports.Saved = report;

        // Act
        JsonElement session = Data(page.OnGetSession());
        JsonElement result = Data(await page.OnGetReportAsync(_start, _start.AddDays(1), false, 0, Guid.Empty, _ct, all: all));
        JsonElement state = Data(await page.OnGetStatusAsync(_ct));

        // Assert
        Assert.True(session.GetProperty("authenticated").GetBoolean());
        Assert.Equal(64, session.GetProperty("imageScope").GetString()?.Length);
        Assert.False(string.IsNullOrEmpty(session.GetProperty("token").GetString()));
        Assert.Equal(version, result.GetProperty("version").GetGuid());
        Assert.Equal(version, state.GetProperty("version").GetGuid());
        Assert.Equal(missing, setup.Queue.Current().ProjectsOnly);
        Assert.Equal(missing, setup.Queue.Current().Running);
        ReportWindow? window = Assert.Single(setup.Reports.Reads);
        Assert.NotNull(window);
        Assert.Equal(TimeSpan.Zero, window.Start.Offset);
        Assert.Equal(_start.UtcDateTime, window.Start.UtcDateTime);
        Assert.Equal(_start.AddDays(1).UtcDateTime, window.End.UtcDateTime);
        Assert.False(window.Done);
        Assert.False(window.Created);
        Assert.Equal(all, window.All);
    }

    /// <summary>Некорректный диапазон или ошибка привязки формы не вызывают чтение и запись.</summary>
    [Fact]
    public async Task InvalidInputStopsBeforeStorage()
    {
        // Arrange
        await using PageServices setup = new();
        IndexModel page = setup.Page<IndexModel>();
        Guid version = Guid.Empty;

        // Act
        JsonResult empty = await page.OnGetReportAsync(_start, _start, true, 0, version, _ct);
        JsonResult negative = await page.OnGetReportAsync(_start, _start.AddDays(1), true, -1, version, _ct);
        JsonResult conflict = await page.OnGetReportAsync(_start, _start.AddDays(1), true, 0, version, _ct, created: true);
        JsonResult mixed = await page.OnGetReportAsync(_start, _start.AddDays(1), true, 0, version, _ct, all: true);
        JsonResult kind = await page.OnGetCatalogAsync("unknown", null, 0, version, _ct);
        JsonResult offset = await page.OnGetCatalogAsync("log", null, -1, version, _ct);
        page.ModelState.AddModelError("input", "invalid");
        JsonResult date = await page.OnGetReportAsync(_start, _start.AddDays(1), true, 0, version, _ct);
        JsonResult schedule = await page.OnPostScheduleAsync(true, "12:45", _ct);

        // Assert
        Assert.All(new[] { empty, negative, conflict, mixed, kind, offset, date, schedule }, item => Error(item, 400));
        Assert.Empty(setup.Reports.Reads);
        Assert.Empty(setup.Reports.Searches);
        Assert.False(setup.Schedule.Enabled);
        Assert.False(setup.Queue.Current().Running);
    }

    /// <summary>Устаревшие страницы, справочники и запрос восстановления не меняют очередь.</summary>
    [Fact]
    public async Task RejectsStaleVersionAndQueuesOnlyConfirmedRestore()
    {
        // Arrange
        await using PageServices setup = new();
        IndexModel page = setup.Page<IndexModel>();
        Guid version = Guid.NewGuid();
        Guid stale = Guid.NewGuid();
        setup.Reports.Saved = new Report("https://example.atlassian.net", null, [], null) { Version = version };

        // Act
        JsonResult next = await page.OnGetReportAsync(_start, _start.AddDays(1), true, 500, stale, _ct);
        JsonResult oldCatalog = await page.OnGetCatalogAsync("issue", "  ABC  ", 60, stale, _ct);
        JsonElement current = Data(await page.OnGetCatalogAsync("user", null, 0, version, _ct));
        JsonResult rejected = await page.OnPostRestoreAsync(stale, _ct);

        // Assert
        Error(next, 409);
        Error(oldCatalog, 409);
        Error(rejected, 409);
        Assert.Equal(0, current.GetProperty("count").GetInt32());
        Assert.Equal([("issue", "ABC", 60), ("user", "", 0)], setup.Reports.Searches);
        Assert.False(setup.Queue.Current().Running);

        // Act
        JsonResult accepted = await page.OnPostRestoreAsync(version, _ct);
        JsonResult conflict = page.OnPostSync();

        // Assert
        Assert.True(Data(accepted).GetProperty("running").GetBoolean());
        Error(conflict, 409);
        Assert.Equal(version, setup.Queue.Current().RestoreVersion);
    }

    /// <summary>Только явный запрос запускает полную загрузку и не вытесняет активное задание.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QueuesRequestedMode(bool full)
    {
        // Arrange
        await using PageServices setup = new();
        IndexModel page = setup.Page<IndexModel>();

        // Act
        JsonResult accepted = page.OnPostSync(full);
        JsonResult conflict = page.OnPostSync(!full);

        // Assert
        Assert.Equal(full, Data(accepted).GetProperty("full").GetBoolean());
        Error(conflict, 409);
        Assert.Equal(full, setup.Queue.Current().Full);
    }

    /// <summary>Проверяет сохранение и последующее чтение времени запуска на границах суток.</summary>
    [Theory]
    [InlineData("00:00")]
    [InlineData("23:59")]
    public async Task RoundTripsSchedule(string time)
    {
        // Arrange
        await using PageServices setup = new();
        IndexModel page = setup.Page<IndexModel>();

        // Act
        JsonElement saved = Data(await page.OnPostScheduleAsync(true, time, _ct));
        JsonElement result = Data(await page.OnGetScheduleAsync(_ct));

        // Assert
        Assert.True(saved.GetProperty("enabled").GetBoolean());
        Assert.Equal(time, result.GetProperty("time").GetString());
        Assert.True(result.GetProperty("enabled").GetBoolean());
    }

    /// <summary>Проверяет отсутствие записи при некорректном ответе Jira и при недоступном списании.</summary>
    [Fact]
    public async Task FailedDiscussionKeepsStoredComment()
    {
        // Arrange
        await using PageServices setup = new();
        setup.Details.Worklog = new("Старый", _start);
        IndexModel page = setup.Page<IndexModel>();

        // Act
        JsonResult missing = await page.OnGetCommentAsync("ABC-1", "2", _ct);
        JsonResult issue = await page.OnGetCommentsAsync("ABC-2", 0, _ct);
        JsonResult refresh = await page.OnPostRefreshCommentAsync("ABC-1", "1", _ct);
        JsonElement stored = Data(await page.OnGetCommentAsync("ABC-1", "1", _ct));

        // Assert
        Error(missing, 404);
        Error(issue, 404);
        Error(refresh, 502);
        Assert.Equal("Старый", stored.GetProperty("value").GetString());
        Assert.Equal(_start, stored.GetProperty("loadedAt").GetDateTimeOffset());
        Assert.Equal(0, setup.Details.Writes);
        Assert.Equal("/rest/api/3/issue/ABC-1/worklog/1", Assert.Single(setup.Transport.Paths));
    }

    /// <summary>Отсутствие профиля не вызывает обращений за картинкой и не раскрывает данные гостю.</summary>
    [Fact]
    public async Task MissingAvatarReturnsPlaceholderOnlyForAdmin()
    {
        // Arrange
        await using PageServices setup = new();
        IndexModel page = setup.Page<IndexModel>();

        // Act
        IActionResult missing = await page.OnGetAvatarAsync("unknown", _ct);
        IActionResult denied = await setup.Page<IndexModel>(null).OnGetAvatarAsync("unknown", _ct);

        // Assert
        FileContentResult image = Assert.IsType<FileContentResult>(missing);
        Assert.Equal("image/gif", image.ContentType);
        Assert.False(page.Response.Headers.ContainsKey("X-Image-Version"));
        Assert.Equal("GIF89a"u8.ToArray(), image.FileContents[..6]);
        Assert.Equal(new byte[] { 1, 0, 1, 0 }, image.FileContents[6..10]);
        Assert.Equal("nosniff", page.Response.Headers.XContentTypeOptions.ToString());
        Assert.IsType<NotFoundResult>(denied);
        Assert.Empty(setup.Transport.Paths);
    }

    /// <summary>Заглушку не сохраняют вместо аватара. После истечения паузы доступна новая попытка.</summary>
    [Theory]
    [InlineData(System.Net.HttpStatusCode.NotFound, 1440)]
    [InlineData(System.Net.HttpStatusCode.ServiceUnavailable, 10)]
    public async Task UnavailableAvatarRespectsRetryWindow(System.Net.HttpStatusCode status, int minutes)
    {
        // Arrange
        const string SITE = "https://example.atlassian.net";
        await using PageServices setup = new(transport: new ImageClient { Status = status });
        IndexModel page = setup.Page<IndexModel>();
        await setup.Details.SaveAuthorsAsync(SITE, [new JiraUser("u", "Alex", "/avatar")], _ct);

        // Act
        IActionResult first = await page.OnGetAvatarAsync("u", _ct);
        setup.Clock.Now = setup.Clock.Now.AddMinutes(minutes).AddSeconds(-1);
        IActionResult second = await page.OnGetAvatarAsync("u", _ct);

        // Assert
        Assert.Equal("image/gif", Assert.IsType<FileContentResult>(first).ContentType);
        Assert.Equal("image/gif", Assert.IsType<FileContentResult>(second).ContentType);
        Assert.Single(setup.Transport.Paths);
        AvatarSource? source = await setup.Details.FindAsync(SITE, "u", _ct);
        Assert.NotNull(source);
        Assert.Null(source.Image);

        // Act
        setup.Clock.Now = setup.Clock.Now.AddSeconds(1);
        await page.OnGetAvatarAsync("u", _ct);

        // Assert
        Assert.Equal(2, setup.Transport.Paths.Count);
    }

    /// <summary>Проверяет выдачу двоичных данных без интерпретации содержимого как HTML.</summary>
    [Fact]
    public async Task ReturnsProtectedImages()
    {
        // Arrange
        await using PageServices setup = new();
        IndexModel page = setup.Page<IndexModel>();
        await setup.Details.SaveAuthorsAsync("https://example.atlassian.net",
            [new JiraUser("u", "Alex", "/avatar")], _ct);

        // Act
        IActionResult type = await page.OnGetTypeIconAsync("10001", _ct);
        IActionResult project = await page.OnGetProjectIconAsync("EMPTY", _ct);
        IActionResult avatar = await page.OnGetAvatarAsync("u", _ct);

        // Assert
        Assert.All(new[] { type, project, avatar }, action =>
        {
            FileContentResult image = Assert.IsType<FileContentResult>(action);
            Assert.Equal("image/png", image.ContentType);
            Assert.Equal(setup.Transport.Bytes, image.FileContents);
        });
        Assert.Equal("nosniff", page.Response.Headers.XContentTypeOptions.ToString());
        Assert.Equal("default-src 'none'; sandbox", page.Response.Headers.ContentSecurityPolicy.ToString());
        Assert.Equal(3, setup.Transport.Paths.Count);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(setup.Transport.Bytes)),
            page.Response.Headers["X-Image-Version"].ToString());
    }

    /// <summary>Список версий работает без загрузки картинок и сохраняет раздельные ключи.</summary>
    [Fact]
    public async Task ReadsImageVersionsWithoutDownloadingFiles()
    {
        // Arrange
        await using PageServices setup = new();
        setup.ImageIndex.Versions.Projects["A"] = "one";
        setup.ImageIndex.Versions.Types["A"] = "two";
        setup.ImageIndex.Versions.Avatars["A"] = null;
        IndexModel page = setup.Page<IndexModel>();

        // Act
        JsonElement data = Data(await page.OnGetImageVersionsAsync(_ct));

        // Assert
        Assert.Equal("one", data.GetProperty("projects").GetProperty("A").GetString());
        Assert.Equal("two", data.GetProperty("types").GetProperty("A").GetString());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("avatars").GetProperty("A").ValueKind);
        Assert.Empty(setup.Transport.Paths);
    }

    /// <summary>Описание возвращается отдельно и только для действующей редакции.</summary>
    [Fact]
    public async Task ReadsOnlySavedDescription()
    {
        // Arrange
        await using PageServices setup = new();
        IndexModel page = setup.Page<IndexModel>();
        Guid revision = setup.Details.Revision;
        setup.Details.Description = new IssueDescription(new JiraBody(JsonSerializer.SerializeToElement("private"), "private"));

        // Act
        JsonElement body = Data(await page.OnGetDescriptionAsync("ABC-1", revision, _ct));
        JsonResult stale = await page.OnGetDescriptionAsync("ABC-1", Guid.NewGuid(), _ct);
        JsonResult missing = await page.OnGetDescriptionAsync("", revision, _ct);
        setup.Details.Description = new IssueDescription(null);
        JsonElement empty = Data(await page.OnGetDescriptionAsync("ABC-1", revision, _ct));

        // Assert
        Assert.Equal("private", body.GetProperty("body").GetProperty("text").GetString());
        Assert.Single(body.EnumerateObject());
        Error(stale, 409);
        Error(missing, 404);
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("body").ValueKind);
        Assert.Empty(setup.Transport.Paths);
    }

    /// <summary>Извлекает данные успешного JSON-ответа с настройками сериализации веб-приложения.</summary>
    private static JsonElement Data(JsonResult result)
    {
        Assert.Null(result.StatusCode);
        JsonElement body = JsonSerializer.SerializeToElement(result.Value, JsonSerializerOptions.Web);
        Assert.True(body.GetProperty("success").GetBoolean());

        return body.GetProperty("data");
    }

    /// <summary>Проверяет статус, сообщение об ошибке и отсутствие данных в ответе.</summary>
    private static void Error(JsonResult result, int status)
    {
        JsonElement body = JsonSerializer.SerializeToElement(result.Value, JsonSerializerOptions.Web);

        Assert.Equal(status, result.StatusCode);
        Assert.False(body.GetProperty("success").GetBoolean());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("message").GetString()));
        Assert.False(body.TryGetProperty("data", out _));
    }
}
