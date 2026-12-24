using System.Net;
using System.Text;
using System.Text.Json;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace JiraTimeline.Tests.Web;

/// <summary>Проверяет загрузку приватных данных через настоящий клиент с синтетическими ответами Jira.</summary>
public class IssueContentImportTests
{
    private const string PROFILE = """{"accountId":"owner"}""";
    private const string EMPTY = """{"lastPage":true,"values":[]}""";
    private const string SECOND = """
        {"startAt":1,"total":2,"comments":[{"id":"22","created":"2026-03-02T09:00:00Z","body":null}]}
        """;
    private const string PAGE = """
        {"issues":[{"id":"101","key":"P-1","fields":{
          "summary":"Test","project":{"key":"P"},"issuetype":{"name":"Task"},
          "status":{"id":"8","name":"Open","statusCategory":{"key":"new"}},
          "created":"2026-03-01T10:00:00Z","updated":"2026-03-04T10:00:00Z","creator":{"accountId":"writer"},
          "description":{"type":"doc","version":1,"content":[{"type":"paragraph","content":[
            {"type":"text","text":"private-description","marks":[{"type":"strong"}]}]}]},
          "attachment":[{"id":"54","filename":"private.jpg","mimeType":"image/jpeg","size":42,
            "created":"2026-03-01T10:00:00Z","author":{"accountId":"alice"},"content":"https://example.invalid/secret"},
            {"id":"53","filename":"private.jpg","size":0,"created":"2026-03-01T10:00:01Z"}],
          "comment":{"startAt":0,"total":2,"comments":[{"id":"21","issueId":"101","author":{"accountId":"alice"},
            "created":"2026-03-01T13:00:00+0300","updated":"2026-03-02T00:00:00Z","updateAuthor":{"accountId":"bob"},
            "visibility":{"type":"role","identifier":"17"},"jsdPublic":false,
            "body":{"type":"doc","content":[{"type":"text","text":"private-comment"}]}}]},
          "worklog":{"startAt":0,"total":1,"worklogs":[{"id":"11","started":"2026-03-01T10:00:00Z",
            "author":{"accountId":"a","displayName":"Alex"},"timeSpentSeconds":60,
            "visibility":{"type":"group","value":"dev"},"comment":{"type":"doc","content":[
              {"type":"text","text":"private-log"}]}}]}
        }}],"isLast":true}
        """;
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    /// <summary>После изменения числа комментариев начинает с нуля и не оставляет текст первой попытки.</summary>
    [Fact]
    public async Task RestartsDiscussionWithoutReusingEmbeddedComments()
    {
        // Arrange
        const string changed = """{"startAt":1,"total":3,"comments":[]}""";
        const string fresh = """
            {"startAt":0,"total":1,"comments":[{"id":"21","created":"2026-03-01T10:00:00Z","body":"fresh"}]}
            """;
        await using PageServices setup = new(transport: Transport(PAGE, changed, fresh, ImageClient.NO_CHANGES));

        // Act
        Issue issue = await ReadOneAsync(setup);

        // Assert
        Assert.Equal("fresh", Assert.Single(issue.Content!.Comments).Note.Body!.Text);
        Assert.Equal(4, setup.Transport.Paths.Count);
        Assert.EndsWith("issue/101/comment?startAt=0&maxResults=100&orderBy=created", setup.Transport.Paths[2]);
    }

    /// <summary>Сохраняет ADF без потери разметки, пустые поля и одноимённые вложения по ID.</summary>
    [Fact]
    public async Task ReadsPrivateHistoryAndAllFileTypesWithoutDownloads()
    {
        // Arrange
        await using PageServices setup = new(transport: Transport(PAGE, SECOND, ImageClient.NO_CHANGES));

        // Act
        Issue issue = await ReadOneAsync(setup);
        string json = JsonSerializer.Serialize(new Report("example", null, [issue], []));

        // Assert
        Assert.Equal(3, setup.Transport.Paths.Count);
        Assert.Contains("description,creator,updated,comment,attachment", setup.Transport.Paths[0]);
        Assert.EndsWith("issue/101/comment?startAt=1&maxResults=100&orderBy=created", setup.Transport.Paths[1]);
        IssueContent content = Assert.IsType<IssueContent>(issue.Content);
        Assert.Equal("writer", content.Creator?.AccountId);
        Assert.Equal("private-description", content.Description?.Text);
        Assert.Contains("strong", content.Description!.Source.GetRawText());
        Assert.Equal(["53", "54"], content.Attachments.Select(item => item.Id));
        Assert.Equal(0, content.Attachments[0].Size);
        Assert.Equal("alice", content.Attachments[1].Author?.AccountId);
        Assert.DoesNotContain("example.invalid", JsonSerializer.Serialize(content));
        Assert.Equal(["21", "22"], content.Comments.Select(item => item.Id));
        Assert.Null(content.Comments[1].Note.Body);
        JiraNote note = content.Comments[0].Note;
        Assert.Equal("private-comment", note.Body?.Text);
        Assert.Equal(10, note.Created?.Hour);
        Assert.Equal(2, note.Updated?.Day);
        Assert.Equal("bob", note.UpdateAuthor?.AccountId);
        Assert.False(note.JsdPublic);
        Assert.Equal("17", note.Visibility?.GetProperty("identifier").GetString());
        JiraNote work = Assert.IsType<JiraNote>(Assert.Single(issue.Entries).Note);
        Assert.Equal("dev", work.Visibility?.GetProperty("value").GetString());
        Assert.Equal("private-log", work.Body?.Text);
        Assert.DoesNotContain("private", json);
        Assert.DoesNotContain("alice", json);
    }

    /// <summary>Повтор обсуждения не публикуется, правки и исчезновение доступных объектов меняют снимок.</summary>
    [Theory]
    [InlineData("repeat")]
    [InlineData("edit")]
    [InlineData("visibility")]
    [InlineData("remove")]
    [InlineData("attachment")]
    public async Task DetectsPrivateChangesOnly(string change)
    {
        // Arrange
        string second = SECOND;
        string page = PAGE;
        if (change == "edit")
        {
            page = PAGE.Replace("private-comment", "changed");
        }
        else if (change == "visibility")
        {
            page = PAGE.Replace("\"identifier\":\"17\"", "\"identifier\":\"18\"");
        }
        else if (change == "remove")
        {
            using JsonDocument document = JsonDocument.Parse(PAGE);
            JsonElement fields = document.RootElement.GetProperty("issues")[0].GetProperty("fields");
            page = PAGE.Replace(fields.GetProperty("attachment").GetRawText(), "[]")
                .Replace(fields.GetProperty("description").GetRawText(), "null");
            second = """{"startAt":1,"total":2,"comments":[{"id":"23","created":"2026-03-03T00:00:00Z","body":""}]}""";
        }
        else if (change == "attachment")
        {
            page = PAGE.Replace("private.jpg", "changed.pdf");
        }

        await using PageServices setup = new(transport: Transport(PAGE, SECOND, ImageClient.NO_CHANGES, PROFILE, page, second, ImageClient.NO_CHANGES, EMPTY, EMPTY));
        Issue original = await ReadOneAsync(setup);
        Seed(setup, original);

        // Act
        await setup.Services.GetRequiredService<SyncService>().RunAsync(_ct);

        // Assert
        ImportBatch batch = Assert.IsType<ImportBatch>(setup.Reports.Batch);
        if (change == "repeat")
        {
            Assert.Empty(batch.Originals!);
            Assert.Empty(batch.Report.Issues);
            return;
        }

        Assert.Same(original, Assert.Single(batch.Originals!));
        Issue updated = Assert.Single(batch.Report.Issues);
        Assert.Equal("private-log", Assert.Single(updated.Entries).Note?.Body?.Text);
        IssueContent content = updated.Content!;
        if (change == "remove")
        {
            Assert.Null(content.Description);
            Assert.Empty(content.Attachments);
            Assert.Equal(["21", "23"], content.Comments.Select(item => item.Id));
            Assert.Equal("", content.Comments[1].Note.Body?.Text);
        }
        else if (change == "visibility")
        {
            Assert.Equal("18", content.Comments[0].Note.Visibility?.GetProperty("identifier").GetString());
        }
        else if (change == "edit")
        {
            Assert.Equal("changed", content.Comments[0].Note.Body?.Text);
        }
        else
        {
            Assert.All(content.Attachments, item => Assert.Equal("changed.pdf", item.Filename));
        }
    }

    /// <summary>Отдельный журнал учитывает изменение и очистку текста без изменения длительности.</summary>
    [Theory]
    [InlineData("new")]
    [InlineData(null)]
    public async Task UpdatesOnlyWorklogBody(string? text)
    {
        // Arrange
        string log = JsonSerializer.Serialize(new[] { new
        {
            id = "11", issueId = "101", started = "2026-03-01T10:00:00Z", timeSpentSeconds = 60,
            author = new { accountId = "a", displayName = "Alex" }, comment = text,
            visibility = new { type = "group", value = "dev" }
        } });
        await using PageServices setup = new(transport: Transport(PAGE, SECOND, ImageClient.NO_CHANGES, PROFILE,
            """{"issues":[],"isLast":true}""", """{"lastPage":true,"values":[{"worklogId":11}]}""", EMPTY, log));
        Issue original = await ReadOneAsync(setup);
        Seed(setup, original);

        // Act
        await setup.Services.GetRequiredService<SyncService>().RunAsync(_ct);

        // Assert
        Issue updated = Assert.Single(setup.Reports.Batch!.Report.Issues);
        Assert.Same(original.Content, updated.Content);
        JiraNote note = Assert.IsType<JiraNote>(Assert.Single(updated.Entries).Note);
        Assert.Equal(text, note.Body?.Text);
    }

    /// <summary>Без вложенной страницы запрашивает обсуждение с нуля по ID задачи.</summary>
    [Fact]
    public async Task FetchesMissingFirstPageById()
    {
        // Arrange
        string page = PAGE.Replace("\"comment\":{\"startAt\"", "\"other\":{\"startAt\"");
        await using PageServices setup = new(transport: Transport(page, """{"startAt":0,"total":0,"comments":[]}""", ImageClient.NO_CHANGES));

        // Act
        Issue issue = await ReadOneAsync(setup);

        // Assert
        Assert.Empty(issue.Content!.Comments);
        Assert.EndsWith("issue/101/comment?startAt=0&maxResults=100&orderBy=created", setup.Transport.Paths[1]);
    }

    /// <summary>Повтор ID вложения или неверный размер останавливает проход до публикации.</summary>
    [Theory]
    [InlineData("\"53\"", "\"54\"")]
    [InlineData("\"size\":42", "\"size\":-1")]
    public async Task RejectsInvalidAttachments(string previous, string invalid)
    {
        // Arrange
        await using PageServices setup = new(transport: Transport(PAGE, SECOND, ImageClient.NO_CHANGES, PROFILE, PAGE.Replace(previous, invalid)));
        Seed(setup, await ReadOneAsync(setup));
        ImportBatch? original = setup.Reports.Batch;

        // Act
        Exception? error = await Record.ExceptionAsync(() => setup.Services.GetRequiredService<SyncService>().RunAsync(_ct));

        // Assert
        Assert.IsType<InvalidDataException>(error);
        Assert.Same(original, setup.Reports.Batch);
        Assert.Null(setup.Queue.Current().CheckedAt);
    }

    /// <summary>Не допускает частичной публикации при ошибке после получения первой страницы.</summary>
    [Theory]
    [InlineData("""{"startAt":0,"total":2,"comments":[]}""", 14)]
    [InlineData("""{"startAt":1,"total":3,"comments":[]}""", 14)]
    [InlineData("""{"startAt":1,"total":2,"comments":[]}""", 6)]
    [InlineData("""{"startAt":1,"total":2,"comments":[{"id":"21","created":"2026-03-01T00:00:00Z"}]}""", 6)]
    [InlineData("""{"startAt":1,"total":2,"comments":[{"id":"22","issueId":"99"}]}""", 6)]
    public async Task RejectsBrokenHistory(string second, int requests)
    {
        // Arrange
        const string shifted = """{"startAt":1,"total":1,"comments":[]}""";
        using JsonDocument document = JsonDocument.Parse(PAGE);
        string current = document.RootElement.GetProperty("issues")[0].GetRawText();
        await using PageServices setup = new(transport: Transport(PAGE, SECOND, ImageClient.NO_CHANGES, PROFILE,
            PAGE, second, shifted, shifted, shifted, current, second, shifted, shifted, shifted));
        Seed(setup, await ReadOneAsync(setup));
        ImportBatch? previous = setup.Reports.Batch;

        // Act
        Exception? error = await Record.ExceptionAsync(() => setup.Services.GetRequiredService<SyncService>().RunAsync(_ct));

        // Assert
        Assert.IsType<InvalidDataException>(error);
        Assert.Equal(requests, setup.Transport.Paths.Count);
        Assert.Same(previous, setup.Reports.Batch);
        Assert.Null(setup.Queue.Current().CheckedAt);
    }

    /// <summary>Читает одну карточку полным поиском без внешних подключений.</summary>
    private async Task<Issue> ReadOneAsync(PageServices setup)
    {
        List<Issue> issues = [];
        await foreach (Issue issue in setup.Services.GetRequiredService<IJiraSource>().ReadAsync(_ct))
        {
            issues.Add(issue);
        }

        return Assert.Single(issues);
    }

    /// <summary>Подготавливает предыдущий успешный проход.</summary>
    private static void Seed(PageServices setup, Issue issue)
    {
        DateTimeOffset previous = setup.Clock.GetUtcNow().AddHours(-1);
        Report report = new("https://example.atlassian.net", previous, [issue], []);
        setup.Reports.Saved = report;
        setup.Reports.Batch = new ImportBatch(report, [], new SyncCheckpoint(previous, previous, previous));
    }

    /// <summary>Отвечает строго по порядку, неожиданный запрос завершает тест ошибкой.</summary>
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
