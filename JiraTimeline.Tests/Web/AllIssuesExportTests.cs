using ClosedXML.Excel;
using JiraTimeline.Application.Models;
using JiraTimeline.Pages;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace JiraTimeline.Tests.Web;

/// <summary>Сверяет нулевые строки и часы в книге для объединённой выборки.</summary>
public class AllIssuesExportTests
{
    /// <summary>Выгрузка включает каждую причину отбора, но исключает часы вне периода.</summary>
    [Fact]
    public async Task ExportsOnlyPeriodHoursAndChecksZeroRows()
    {
        // Arrange
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using PageServices setup = new();

        IndexModel page = setup.Page<IndexModel>();
        DateTimeOffset start = DateTimeOffset.UnixEpoch.AddDays(1);
        DateTimeOffset end = start.AddDays(1);
        Guid version = Guid.NewGuid();
        TimeEntry log = new("1", start, 3600, "a", "Alex");
        Issue created = new("P-1", "New", "P", "Task", "Open", "Low", "", "", start, null, false, []);
        Issue older = created with { Created = start.AddDays(-1) };
        Issue solved = older with { Key = "P-2", Resolved = start, Entries = [log with { Started = start.AddSeconds(-1) }] };
        Issue worked = older with { Key = "P-3", Entries = [log, log with { Id = "2", Started = end }] };
        setup.Reports.Saved = new Report("https://example.invalid", end, [created, solved, worked], []) { Version = version };
        ExportQuery query = new(version, start, end, false, "UTC", ["P-1", "P-2", "P-3"], null, null, 1, 3600, All: true);

        // Act
        IActionResult result = await page.OnPostExportAsync(query, ct);
        IActionResult byAuthor = await page.OnPostExportAsync(query with { Author = "a" }, ct);
        IActionResult outside = await page.OnPostExportAsync(query with
        {
            Keys = ["P-1"], Start = start.AddDays(-1), End = start, Entries = 0, Seconds = 0
        }, ct);

        // Assert
        Assert.All(setup.Reports.Reads, window => Assert.True(window!.All));
        Assert.Equal(400, Assert.IsType<JsonResult>(byAuthor).StatusCode);
        Assert.Equal(400, Assert.IsType<JsonResult>(outside).StatusCode);
        using XLWorkbook book = new(new MemoryStream(Assert.IsType<FileContentResult>(result).FileContents));

        IXLWorksheet tasks = book.Worksheet("Задачи");
        Assert.Contains("Все ·", tasks.Cell("A2").GetString());
        Assert.Equal(0, tasks.Cell("F5").GetDouble());
        Assert.Equal(0, tasks.Cell("F6").GetDouble());
        Assert.Equal(1, tasks.Cell("F7").GetDouble());
        Assert.Equal(5, book.Worksheet("Списания").LastRowUsed()!.RowNumber());
    }
}
