using System.Net;
using System.Text;
using System.Text.Json;
using JiraTimeline.Pages;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace JiraTimeline.Tests.Web;

/// <summary>Проверяет загрузку при просмотре, повторное чтение и ручное обновление в разных запросах сайта.</summary>
public class CommentCacheTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    /// <summary>Пустой текст сохраняется до ручного обновления. Проверка доступа действует и для копии.</summary>
    [Fact]
    public async Task CachesEmptyWorklogUntilExplicitRefresh()
    {
        // Arrange
        using ImageClient transport = Transport("""{"id":"1"}""", """{"id":"1","comment":"Добавлен"}""");
        await using PageServices setup = new(transport: transport);
        IndexModel page = setup.Page<IndexModel>();

        // Act
        JsonElement first = Data(await page.OnGetCommentAsync("ABC-1", "1", _ct));
        setup.Clock.Now = setup.Clock.Now.AddDays(10);
        JsonElement copy = Data(await setup.Page<IndexModel>().OnGetCommentAsync("ABC-1", "1", _ct));

        // Assert
        Assert.Equal("", first.GetProperty("value").GetString());
        Assert.Equal(first.GetRawText(), copy.GetRawText());
        Assert.Single(transport.Paths);
        Assert.Equal(404, (await page.OnGetCommentAsync("ABC-1", "", _ct)).StatusCode);
        Assert.Equal(401, (await setup.Page<IndexModel>(null).OnGetCommentAsync("ABC-1", "1", _ct)).StatusCode);

        // Act
        JsonElement fresh = Data(await page.OnPostRefreshCommentAsync("ABC-1", "1", _ct));
        JsonElement saved = Data(await page.OnGetCommentAsync("ABC-1", "1", _ct));
        setup.Details.Removed = true;

        // Assert
        Assert.Equal("Добавлен", fresh.GetProperty("value").GetString());
        Assert.Equal(setup.Clock.Now, fresh.GetProperty("loadedAt").GetDateTimeOffset());
        Assert.Equal(fresh.GetRawText(), saved.GetRawText());
        Assert.Equal(404, (await page.OnGetCommentAsync("ABC-1", "1", _ct)).StatusCode);
        Assert.Equal(2, transport.Paths.Count);
        Assert.Equal(2, setup.Details.Writes);
    }

    /// <summary>Страницы и сортировки независимы. Ошибка не меняет дату или текст.</summary>
    [Fact]
    public async Task CachesOnlyOpenedPagesAndRetainsLastSuccess()
    {
        // Arrange
        const string EMPTY = """{"startAt":0,"total":0,"comments":[]}""";
        const string PAGE = """{"startAt":0,"total":1,"comments":[{"id":"7","created":"2026-03-19T13:40:00Z","body":"Ответ"}]}""";
        using ImageClient transport = Transport(EMPTY, PAGE, """{"startAt":1,"total":1,"comments":[]}""", PAGE, "{}");
        await using PageServices setup = new(transport: transport);
        IndexModel page = setup.Page<IndexModel>();

        // Act
        JsonElement first = Data(await page.OnGetCommentsAsync("ABC-1", 0, _ct));
        setup.Clock.Now = setup.Clock.Now.AddDays(10);
        JsonElement copy = Data(await setup.Page<IndexModel>().OnGetCommentsAsync("ABC-1", 0, _ct));

        // Assert
        Assert.Empty(first.GetProperty("value").GetProperty("comments").EnumerateArray());
        Assert.Equal(first.GetRawText(), copy.GetRawText());
        Assert.Single(transport.Paths);
        Assert.Equal(404, (await page.OnGetCommentsAsync("ABC-1", -1, _ct)).StatusCode);

        // Act
        JsonElement reverse = Data(await page.OnGetCommentsAsync("ABC-1", 0, _ct, false));
        JsonElement next = Data(await page.OnGetCommentsAsync("ABC-1", 1, _ct, false));
        JsonElement fresh = Data(await page.OnPostRefreshCommentsAsync("ABC-1", 0, true, _ct));
        setup.Clock.Now = setup.Clock.Now.AddHours(1);
        JsonResult failure = await page.OnPostRefreshCommentsAsync("ABC-1", 0, true, _ct);
        JsonElement saved = Data(await page.OnGetCommentsAsync("ABC-1", 0, _ct));
        setup.Details.Removed = true;

        // Assert
        Assert.Equal(1, reverse.GetProperty("value").GetProperty("total").GetInt32());
        Assert.Equal(1, next.GetProperty("value").GetProperty("start").GetInt32());
        Assert.Equal("Ответ", fresh.GetProperty("value").GetProperty("comments")[0].GetProperty("text").GetString());
        Assert.Equal(setup.Clock.Now.AddHours(-1), fresh.GetProperty("loadedAt").GetDateTimeOffset());
        Assert.Equal(502, failure.StatusCode);
        Assert.Equal(fresh.GetRawText(), saved.GetRawText());
        Assert.Equal(404, (await page.OnGetCommentsAsync("ABC-1", 0, _ct)).StatusCode);
        Assert.Equal(5, transport.Paths.Count);
        Assert.Equal(4, setup.Details.Writes);
    }

    private static JsonElement Data(JsonResult result)
    {
        Assert.Null(result.StatusCode);
        return JsonSerializer.SerializeToElement(result.Value, JsonSerializerOptions.Web).GetProperty("data");
    }

    private static ImageClient Transport(params string[] replies)
    {
        Queue<string> queue = new(replies);
        return new ImageClient
        {
            Reply = (request, _) => new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(queue.Dequeue(), Encoding.UTF8, "application/json")
            }
        };
    }
}
