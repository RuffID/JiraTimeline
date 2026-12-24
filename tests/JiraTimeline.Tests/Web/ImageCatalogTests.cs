using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Hosting;
using JiraTimeline.Pages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace JiraTimeline.Tests.Web;

/// <summary>Проверяет границы кеша и фоновую загрузку без запуска сайта.</summary>
public class ImageCatalogTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    /// <summary>Смена пары Bootstrap исключает повторное использование прежних локальных файлов.</summary>
    [Fact]
    public async Task IsolatesCredentialsAndRejectsVisitors()
    {
        // Arrange
        await using PageServices setup = new();
        ImageCatalog catalog = setup.Services.GetRequiredService<ImageCatalog>();
        IndexModel admin = setup.Page<IndexModel>();
        IndexModel visitor = setup.Page<IndexModel>("other");

        // Act
        string? scope = catalog.Scope(admin.User, "one");

        // Assert
        Assert.NotNull(scope);
        Assert.Equal(scope, catalog.Scope(admin.User, "one"));
        Assert.NotEqual(scope, catalog.Scope(admin.User, "two"));
        Assert.Null(catalog.Scope(visitor.User, "one"));
    }

    /// <summary>Не заменяет старую картинку ошибкой Jira и не запускает следующие запросы при отмене.</summary>
    [Fact]
    public async Task FailedRefreshRetainsProjectIcon()
    {
        // Arrange
        await using PageServices setup = new(transport: new ImageClient { Status = System.Net.HttpStatusCode.ServiceUnavailable });
        IconKey key = new("https://example.atlassian.net", IconKind.Project, "10001");
        setup.ImageIndex.Due.Icons.Add(key);
        IIconStore store = setup.Services.GetRequiredService<IIconStore>();
        JiraImage image = new([1], "image/png");
        await store.SaveAsync(key, image, setup.Clock.Now.AddDays(-1), _ct);
        ImageCatalog catalog = setup.Services.GetRequiredService<ImageCatalog>();

        // Act
        await catalog.RefreshAsync(_ct);
        JiraImage? saved = await store.FindAsync(key, DateTimeOffset.MinValue, _ct);

        // Assert
        Assert.Same(image, saved);
        Assert.Contains("/project/owner/10001", Assert.Single(setup.Transport.Paths));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => catalog.RefreshAsync(new CancellationToken(true)));
        Assert.Single(setup.Transport.Paths);
    }

    /// <summary>Воркер запрашивает просроченную иконку без чтения страницы и останавливается по команде.</summary>
    [Fact]
    public async Task WorkerChecksStoredImagesWithoutPageRequest()
    {
        // Arrange
        TaskCompletionSource requested = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ImageClient transport = new()
        {
            Reply = (_, _) =>
            {
                requested.SetResult();

                return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
            }
        };
        await using PageServices setup = new(transport: transport);
        setup.ImageIndex.Due.Icons.Add(new IconKey("https://example.atlassian.net", IconKind.IssueType, "7"));
        using ImageRefreshWorker worker = new(setup.Services.GetRequiredService<IServiceScopeFactory>(),
            setup.Clock, NullLogger<ImageRefreshWorker>.Instance);

        // Act
        await worker.StartAsync(_ct);
        try
        {
            await requested.Task.WaitAsync(TimeSpan.FromSeconds(5), _ct);
        }
        finally
        {
            await worker.StopAsync(_ct);
        }

        // Assert
        Assert.Contains("/issuetype/owner/7", Assert.Single(transport.Paths));
        Assert.Empty(setup.Reports.Reads);
    }
}
