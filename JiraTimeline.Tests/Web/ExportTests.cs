using System.Text.Json;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Export;
using JiraTimeline.Pages;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace JiraTimeline.Tests.Web;

/// <summary>Проверяет выгрузку из синтетических публикаций и повторно открывает готовые книги.</summary>
public class ExportTests
{
    private static readonly DateTimeOffset START = new(2026, 6, 6, 0, 0, 0, TimeSpan.FromHours(3));
    private static readonly Guid VERSION = Guid.NewGuid();
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    /// <summary>Задаёт запрос на локальную субботу с фильтром автора.</summary>
    private static ExportQuery Query()
    {
        return new ExportQuery(VERSION, START, START.AddDays(1), false, "Europe/Moscow", ["P-1"],
            "a", "Автор Ирина", 1, 90061);
    }

    /// <summary>Создаёт задачу с текстом, похожим на формулу.</summary>
    private static Issue TaskRow(string key, params TimeEntry[] logs)
    {
        return new Issue(key, "=1+2", key.Split('-')[0], "Задача", "Готово", "Высокий", "", "",
            START.AddDays(-2), START, true, logs);
    }

    /// <summary>Собирает страницу одной версии.</summary>
    private static Report Page(params Issue[] tasks)
    {
        return new Report("https://example.invalid", START, tasks, [new JiraProject("10", "P", "Проект")])
        {
            Version = VERSION
        };
    }

    /// <summary>Сверяет выборку на двух страницах, порядок ключей, локальные даты и типы значений.</summary>
    [Fact]
    public async Task ExportsCompleteFilteredWorkbook()
    {
        // Arrange
        await using PageServices setup = new();
        IndexModel page = setup.Page<IndexModel>();
        JiraBody body = new(JsonSerializer.SerializeToElement("private-adf"), "private-text");
        JiraNote note = new(body, START, null, null, null, false);
        Issue first = TaskRow("P-1", new TimeEntry("1", START.AddSeconds(-1), 100, "a", "Ирина"),
            new TimeEntry("2", START.ToUniversalTime(), 90061, "a", "Ирина", "скрытый комментарий") { Note = note },
            new TimeEntry("3", START, 500, "b", "Ирина"),
            new TimeEntry("4", START.AddDays(1), 100, "a", "Ирина")) with
        {
            Content = new IssueContent(body, null, START, [new JiraDiscussionItem("c", null, note)],
                [new JiraAttachment("12", "private-file", 100, null, START, null)])
        };
        Issue second = TaskRow("Q-2", new TimeEntry("5", START.AddHours(1), 1, "a", "Ирина"));
        setup.Reports.ReadPage = window =>
        {
            if (window.Offset == 0)
            {
                return Page(first, TaskRow("P-3")) with { More = true };
            }

            return Page(second) with { Projects = null };
        };
        ExportQuery query = Query() with
        {
            Keys = ["Q-2", "P-1"], ProjectKeys = ["P", "Q"], Entries = 2, Seconds = 90062
        };

        // Act
        IActionResult result = await page.OnPostExportAsync(query, _ct);

        // Assert
        FileContentResult file = Assert.IsType<FileContentResult>(result);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", file.ContentType);
        Assert.EndsWith(".xlsx", file.FileDownloadName);
        Assert.Equal([0, 2], setup.Reports.Reads.Select(window => window!.Offset));
        Assert.All(setup.Reports.Reads, window => Assert.Equal(VERSION, window!.Version));
        using SpreadsheetDocument document = SpreadsheetDocument.Open(new MemoryStream(file.FileContents), false);
        string[] errors = new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Office2019)
            .Validate(document, _ct).Select(error => $"{error.Path?.XPath} {error.Description}").ToArray();
        Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors));
        using XLWorkbook book = new(new MemoryStream(file.FileContents));
        Assert.DoesNotContain(book.Worksheets.SelectMany(sheet => sheet.CellsUsed()),
            cell => cell.GetString().Contains("private-"));
        Assert.Equal(["Обзор", "Проекты", "Задачи", "Списания", "Авторы"], book.Worksheets.Select(sheet => sheet.Name));
        IXLWorksheet summary = book.Worksheet("Обзор");
        Assert.Equal(TimeSpan.FromSeconds(90062), summary.Cell("A5").GetTimeSpan());
        Assert.Equal(2, summary.Cell("B5").GetDouble());
        Assert.Equal("Автор Ирина", summary.Cell("B7").GetString());
        Assert.Equal("P-1", summary.Cell("A12").GetString());
        Assert.Single(summary.ConditionalFormats);
        IXLWorksheet tasks = book.Worksheet("Задачи");
        Assert.Equal("Q-2", tasks.Cell("A5").GetString());
        Assert.Equal("https://example.invalid/browse/P-1", tasks.Cell("A6").GetHyperlink().ExternalAddress.AbsoluteUri);
        Assert.False(tasks.Cell("B6").HasFormula);
        Assert.Equal("=1+2", tasks.Cell("B6").GetString());
        Assert.Equal("[h]:mm:ss", tasks.Cell("E6").Style.NumberFormat.Format);
        Assert.Equal(TimeSpan.FromSeconds(90061), tasks.Cell("E6").GetTimeSpan());
        Assert.Equal(90061 / 3600d, tasks.Cell("F6").GetDouble(), 9);
        Assert.Equal("Переход в «Готово»", tasks.Cell("O6").GetString());
        Assert.True(Assert.Single(tasks.Tables).ShowAutoFilter);
        IXLWorksheet logs = book.Worksheet("Списания");
        Assert.Equal(6, logs.LastRowUsed()!.RowNumber());
        Assert.Equal(START.DateTime, logs.Cell("B6").GetDateTime());
        Assert.Equal("2", logs.Cell("I6").GetString());
        Assert.DoesNotContain(logs.CellsUsed(), cell => cell.GetString().Contains("скрытый"));
        Assert.Equal("Проект", book.Worksheet("Проекты").Cell("B5").GetString());
        Assert.Equal("Q", book.Worksheet("Проекты").Cell("B6").GetString());
        Assert.Equal(2, book.Worksheet("Авторы").Cell("B5").GetDouble());
        Assert.Equal(4, first.Entries.Count);
    }

    /// <summary>Несколько авторов выбираются по ID, без чужих списаний и выхода за границы периода.</summary>
    [Fact]
    public async Task ExportsOnlyEntriesOfSelectedAuthors()
    {
        // Arrange
        await using PageServices setup = new();
        Issue issue = TaskRow("P-1", new TimeEntry("1", START, 60, "a", "Ирина"),
            new TimeEntry("2", START, 90, "b", "Ирина"), new TimeEntry("3", START, 30, "c", "Алексей"),
            new TimeEntry("4", START.AddDays(1), 60, "a", "Ирина"));
        setup.Reports.Saved = Page(issue);
        ExportQuery query = Query() with
        {
            Author = null, Authors = ["a", "c"], Entries = 2, Seconds = 90, Filters = "Автор Ирина, Алексей"
        };
        IndexModel page = setup.Page<IndexModel>();

        // Act
        IActionResult result = await page.OnPostExportAsync(query, _ct);
        IActionResult mismatch = await page.OnPostExportAsync(query with { Seconds = 180 }, _ct);
        IActionResult noLogs = await page.OnPostExportAsync(query with { Done = true, Authors = ["d", "e"] }, _ct);

        // Assert
        using XLWorkbook book = new(new MemoryStream(Assert.IsType<FileContentResult>(result).FileContents));
        Assert.Equal(TimeSpan.FromSeconds(90), book.Worksheet("Обзор").Cell("A5").GetTimeSpan());
        Assert.Equal(2, book.Worksheet("Обзор").Cell("D5").GetDouble());
        IXLWorksheet logs = book.Worksheet("Списания");
        Assert.Equal(6, logs.LastRowUsed()!.RowNumber());
        Assert.Equal(["1", "3"], logs.Range("I5:I6").Cells().Select(cell => cell.GetString()).Order());
        Error(mismatch, 409);
        Error(noLogs, 400);
        Assert.Equal(4, issue.Entries.Count);
    }

    /// <summary>Сохраняет ранние часы в режиме решения и не объединяет авторов с одинаковыми именами.</summary>
    [Fact]
    public async Task IncludesHistoricalEntriesAndCountsDistinctParticipants()
    {
        // Arrange
        await using PageServices setup = new();
        setup.Reports.Saved = Page(TaskRow("P-1", new TimeEntry("1", START.AddDays(-1), 60, "a", "Ирина"),
            new TimeEntry("2", START, 60, "a", "Ирина"), new TimeEntry("3", START, 30, "b", "Ирина")));
        ExportQuery query = Query() with { Done = true, Author = null, Filters = null, Entries = 3, Seconds = 150 };

        // Act
        IActionResult result = await setup.Page<IndexModel>().OnPostExportAsync(query, _ct);

        // Assert
        using XLWorkbook book = new(new MemoryStream(Assert.IsType<FileContentResult>(result).FileContents));
        Assert.Equal(2, book.Worksheet("Обзор").Cell("D5").GetDouble());
        Assert.Equal(1, book.Worksheet("Авторы").Cell("B5").GetDouble());
        Assert.Equal(2, book.Worksheet("Авторы").Cell("D5").GetDouble());
        Assert.Equal(0.8, book.Worksheet("Авторы").Cell("G5").GetDouble(), 6);
        Assert.Equal(START.AddDays(-1).DateTime, book.Worksheet("Списания").Cell("B5").GetDateTime());
    }

    /// <summary>Не вставляет пустую запись в листы без данных и не делит на ноль.</summary>
    [Fact]
    public async Task KeepsDoneTaskWithoutHours()
    {
        // Arrange
        await using PageServices setup = new();
        setup.Reports.Saved = Page(TaskRow("P-1")) with { Projects = null };
        ExportQuery query = Query() with { Done = true, Author = null, Entries = 0, Seconds = 0 };

        // Act
        IActionResult result = await setup.Page<IndexModel>().OnPostExportAsync(query, _ct);

        // Assert
        using XLWorkbook book = new(new MemoryStream(Assert.IsType<FileContentResult>(result).FileContents));
        Assert.Equal(0, book.Worksheet("Задачи").Cell("G5").GetDouble());
        Assert.Equal(4, book.Worksheet("Авторы").LastRowUsed()!.RowNumber());
        Assert.Equal(4, book.Worksheet("Списания").LastRowUsed()!.RowNumber());
        Assert.Empty(book.Worksheet("Обзор").ConditionalFormats);
    }

    /// <summary>Новая задача без часов выгружается без фиктивной даты и длительности только за период создания.</summary>
    [Fact]
    public async Task ExportsOpenIssueWithoutResolution()
    {
        // Arrange
        await using PageServices setup = new();
        Issue open = TaskRow("P-1") with { Created = START, Status = "Open", Resolved = null, ByStatus = false };
        setup.Reports.Saved = Page(open);
        IndexModel page = setup.Page<IndexModel>();
        ExportQuery query = Query() with { Created = true, Author = null, Entries = 0, Seconds = 0 };

        // Act
        IActionResult result = await page.OnPostExportAsync(query, _ct);
        IActionResult done = await page.OnPostExportAsync(query with { Created = false, Done = true }, _ct);
        IActionResult before = await page.OnPostExportAsync(query with { Start = START.AddDays(-1), End = START }, _ct);

        // Assert
        Assert.True(setup.Reports.Reads[0]!.Created);
        using XLWorkbook book = new(new MemoryStream(Assert.IsType<FileContentResult>(result).FileContents));
        IXLWorksheet tasks = book.Worksheet("Задачи");
        Assert.Equal("Open", tasks.Cell("I5").GetString());
        Assert.All(tasks.Range("M5:O5").Cells(), cell => Assert.True(cell.IsEmpty()));
        Assert.IsType<JsonResult>(done);
        Assert.IsType<JsonResult>(before);
    }

    /// <summary>Отказывает до чтения данных без прав или при ошибках параметров.</summary>
    [Fact]
    public async Task RejectsInvalidRequestsBeforeReading()
    {
        // Arrange
        await using PageServices setup = new();
        IndexModel page = setup.Page<IndexModel>();
        ExportQuery query = Query();

        // Act
        IActionResult guest = await setup.Page<IndexModel>(null).OnPostExportAsync(query, _ct);
        IActionResult visitor = await setup.Page<IndexModel>("other").OnPostExportAsync(query, _ct);
        IActionResult empty = await page.OnPostExportAsync(query with { Keys = [] }, _ct);
        IActionResult conflict = await page.OnPostExportAsync(query with { Created = true, Done = true }, _ct);
        IActionResult mixed = await page.OnPostExportAsync(query with { Created = true, All = true }, _ct);
        IActionResult badZone = await page.OnPostExportAsync(query with { TimeZone = "wrong/zone" }, _ct);
        IActionResult duplicate = await page.OnPostExportAsync(query with { Keys = ["P-1", "P-1"] }, _ct);
        IActionResult both = await page.OnPostExportAsync(query with { Authors = ["b", "c"] }, _ct);
        IActionResult repeated = await page.OnPostExportAsync(query with { Author = null, Authors = ["a", "a"] }, _ct);
        IActionResult blank = await page.OnPostExportAsync(query with { Author = null, Authors = ["b", " "] }, _ct);
        IActionResult none = await page.OnPostExportAsync(query with { Author = null, Authors = [] }, _ct);
        IActionResult oversized = await page.OnPostExportAsync(query with { Entries = 1048576 }, _ct);
        page.ModelState.AddModelError("query", "test");
        IActionResult invalid = await page.OnPostExportAsync(query, _ct);

        // Assert
        Error(guest, 401);
        Error(visitor, 401);
        Error(empty, 400);
        Error(conflict, 400);
        Error(mixed, 400);
        Error(badZone, 400);
        Error(duplicate, 400);
        Error(both, 400);
        Error(repeated, 400);
        Error(blank, 400);
        Error(none, 400);
        Error(oversized, 400);
        Error(invalid, 400);
        Assert.Empty(setup.Reports.Reads);
    }

    /// <summary>Отказывает при смене публикации, несовпадении сумм, неполной выборке или чужом проекте.</summary>
    [Fact]
    public async Task RejectsInconsistentPages()
    {
        // Arrange
        await using PageServices setup = new();
        IndexModel page = setup.Page<IndexModel>();
        ExportQuery query = Query();
        Issue issue = TaskRow("P-1", new TimeEntry("1", START, 90061, "a", "Ирина"));
        setup.Reports.Saved = Page(issue);

        // Act
        IActionResult stale = await page.OnPostExportAsync(query with { Version = Guid.NewGuid() }, _ct);
        IActionResult mismatch = await page.OnPostExportAsync(query with { Seconds = 0 }, _ct);
        IActionResult missing = await page.OnPostExportAsync(query with { Keys = ["P-2"] }, _ct);
        IActionResult project = await page.OnPostExportAsync(query with { ProjectKeys = ["Q"] }, _ct);
        IActionResult wrongAuthor = await page.OnPostExportAsync(query with { Author = "b" }, _ct);
        IActionResult outside = await page.OnPostExportAsync(query with { Done = true, End = START, Start = START.AddDays(-1) }, _ct);
        setup.Reports.ReadPage = window =>
        {
            if (window.Offset == 0)
            {
                return Page(TaskRow("P-2")) with { More = true };
            }

            return Page(issue) with { Version = Guid.NewGuid() };
        };
        IActionResult changed = await page.OnPostExportAsync(query, _ct);

        // Assert
        Error(stale, 409);
        Error(mismatch, 409);
        Error(missing, 409);
        Error(project, 400);
        Error(wrongAuthor, 400);
        Error(outside, 400);
        Error(changed, 409);
        Assert.Same(issue, Assert.Single(setup.Reports.Saved.Issues));
    }

    /// <summary>Проверяет стандартный JSON отказа без содержимого файла.</summary>
    private static void Error(IActionResult result, int status)
    {
        JsonResult json = Assert.IsType<JsonResult>(result);
        JsonElement body = JsonSerializer.SerializeToElement(json.Value, JsonSerializerOptions.Web);
        Assert.Equal(status, json.StatusCode);
        Assert.False(body.GetProperty("success").GetBoolean());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("message").GetString()));
        Assert.False(body.TryGetProperty("data", out _));
    }

    /// <summary>Проверяет журнал исходов без текста запроса и содержимого сбоя.</summary>
    [Fact]
    public async Task LogsOutcomesWithoutReportData()
    {
        // Arrange
        await using PageServices setup = new();
        Events events = new();
        ReportExport export = new(setup.Services.GetRequiredService<ExportSelection>(), events);
        IndexModel page = setup.Page<IndexModel>();
        setup.Reports.Saved = Page(TaskRow("P-1", new TimeEntry("1", START, 90061, "a", "Ирина")));
        ExportQuery query = Query();

        // Act
        ServiceResult<byte[]> ok = await export.CreateAsync(page.User, query, _ct);
        ServiceResult<byte[]> refused = await export.CreateAsync(page.User, null, _ct);
        await Assert.ThrowsAsync<OperationCanceledException>(() => export.CreateAsync(page.User, query, new CancellationToken(true)));
        setup.Reports.ReadPage = _ => throw new IOException("private-value");
        ServiceResult<byte[]> failure = await export.CreateAsync(page.User, query, _ct);

        // Assert
        Assert.NotEmpty(ok.Data!);
        Assert.Equal(ServiceError.InvalidExport, refused.Error);
        Assert.Equal(ServiceError.ExportFailed, failure.Error);
        Error(failure.ToJson(), 500);
        Assert.Equal([LogLevel.Information, LogLevel.Warning, LogLevel.Information, LogLevel.Error], events.Levels);
        Assert.Contains("bootstrap", events.Text);
        Assert.DoesNotContain("private-value", events.Text);
        Assert.DoesNotContain("Ирина", events.Text);
    }

    /// <summary>Сохраняет текст и уровни сообщений выгрузки.</summary>
    private class Events : ILogger<ReportExport>
    {
        public List<LogLevel> Levels { get; } = [];
        public string Text { get; private set; } = "";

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
            Levels.Add(logLevel);
            Text += formatter(state, exception) + exception;
        }
    }
}
