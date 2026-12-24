using System.Net;
using System.Security.Claims;
using HttpClientLibrary.Clients;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Infrastructure.Jira;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace JiraTimeline.Tests;

/// <summary>Проверяет реальные байты аватара через подставной транспорт.</summary>
public class AvatarValidationTests
{
    /// <summary>Одного заголовка PNG недостаточно для сохранения файла.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ValidatesBytes(bool valid)
    {
        // Arrange
        ImageClient transport = new();
        if (!valid)
        {
            transport = new ImageClient { Bytes = [1, 2, 3] };
        }

        using HttpClient http = transport.CreateClient("avatar");
        JiraOptions options = new() { Site = "https://example.atlassian.net" };
        AvatarReader reader = new(http, Options.Create(options), NullLogger<AvatarReader>.Instance);

        // Act
        var image = await reader.LoadAsync("/avatar", TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(valid, image.Image is not null);
        Assert.Equal(!valid, image.Retry);
        Assert.Single(transport.Paths);
    }

    /// <summary>После ошибки сети сохраняет прежнюю картинку и повторяет запрос через десять минут.</summary>
    [Theory]
    [InlineData(HttpStatusCode.BadGateway, true)]
    [InlineData(HttpStatusCode.NotFound, false)]
    [InlineData(HttpStatusCode.Gone, false)]
    public async Task KeepsOnlyTransientFailures(HttpStatusCode status, bool keep)
    {
        // Arrange
        ImageClient transport = new() { Status = status };
        using HttpClient http = transport.CreateClient("avatar");
        var options = Options.Create(new JiraOptions { Site = "https://example.atlassian.net" });
        AvatarReader reader = new(http, options, NullLogger<AvatarReader>.Instance);
        JiraReader source = new(new HttpApiClient(http, NullLogger<HttpApiClient>.Instance), options);
        AvatarStoreStub store = new(false);
        Clock clock = new();
        Avatar saved = new([1], "image/png");
        CancellationToken ct = TestContext.Current.CancellationToken;
        await store.CacheAsync(source.Site, "id", "/avatar", new AvatarDownload(saved, false), clock.Now.AddDays(-2), ct);
        ClaimsPrincipal admin = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "bootstrap")], "cookie"));
        DetailsService service = new(source, store, reader, clock);
        ImageCatalog catalog = CreateCatalog(source, service, clock, transport, http);

        // Act
        Avatar? before = await service.AvatarAsync(admin, "id", ct);

        // Assert
        Assert.Same(saved, before);
        Assert.Empty(transport.Paths);

        // Act
        await catalog.RefreshAsync(ct);
        Avatar? first = await service.AvatarAsync(admin, "id", ct);
        clock.Now = clock.Now.AddMinutes(9);
        Avatar? cached = await service.AvatarAsync(admin, "id", ct);

        // Assert
        Assert.Equal(keep, first == saved);
        Assert.Same(first, cached);
        Assert.Single(transport.Paths);

        // Act
        clock.Now = clock.Now.AddMinutes(1);
        await catalog.RefreshAsync(ct);

        // Assert
        if (keep)
        {
            Assert.Equal(2, transport.Paths.Count);
        }
        else
        {
            Assert.Single(transport.Paths);
        }
    }

    /// <summary>Сетевой сбой и некорректный адрес дают временный отказ без выдачи байтов.</summary>
    [Theory]
    [InlineData("/avatar", 1)]
    [InlineData("https://[", 0)]
    public async Task HandlesTransportFailureAndMalformedAddress(string url, int requests)
    {
        // Arrange
        using ImageClient transport = new() { Reply = (_, _) => throw new HttpRequestException("offline") };
        using HttpClient http = transport.CreateClient("avatar");
        JiraOptions options = new() { Site = "https://example.atlassian.net" };
        AvatarReader reader = new(http, Options.Create(options), NullLogger<AvatarReader>.Instance);

        // Act
        AvatarDownload result = await reader.LoadAsync(url, TestContext.Current.CancellationToken);

        // Assert
        Assert.True(result.Retry);
        Assert.Null(result.Image);
        Assert.Equal(requests, transport.Paths.Count);
    }

    /// <summary>Истечение бюджета загрузки сохраняет прежнюю картинку и устанавливает короткий срок повтора.</summary>
    [Fact]
    public async Task PreservesCachedImageWhenDownloadBudgetExpires()
    {
        // Arrange
        using ImageClient transport = new();
        using HttpClient http = transport.CreateClient("avatar");
        HttpApiClient api = new(http, NullLogger<HttpApiClient>.Instance);
        JiraReader source = new(api, Options.Create(new JiraOptions { Site = "https://example.atlassian.net" }));
        AvatarStoreStub store = new(false);
        Clock clock = new();
        Avatar image = new([1], "image/png");
        CancellationToken ct = TestContext.Current.CancellationToken;
        ClaimsPrincipal admin = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "bootstrap")], "cookie"));
        DetailsService service = new(source, store, new ExpiredDownload(), clock);
        ImageCatalog catalog = CreateCatalog(source, service, clock, transport, http);

        await store.CacheAsync(source.Site, "id", "/avatar", new AvatarDownload(image, false), clock.Now.AddDays(-1), ct);

        // Act
        await catalog.RefreshAsync(ct);
        Avatar? result = await service.AvatarAsync(admin, "id", ct);

        // Assert
        Assert.Same(image, result);
        AvatarSource? saved = await store.FindAsync(source.Site, "id", ct);
        Assert.NotNull(saved);
        Assert.True(saved.Retry);
        Assert.Equal(clock.Now, saved.Checked);
    }

    /// <summary>Передаёт фоновому сценарию ранее показанный профиль.</summary>
    private static ImageCatalog CreateCatalog(JiraReader source, DetailsService service, Clock clock,
        ImageClient transport, HttpClient http)
    {
        ImageIndexStub index = new();
        index.Due.Avatars.Add("id");
        ImageReader reader = new(new HttpApiClient(http, NullLogger<HttpApiClient>.Instance), transport);
        ImageService images = new(source, reader, new DiscussionStoreStub(), new IconStoreStub(), clock,
            NullLogger<ImageService>.Instance);

        return new ImageCatalog(source, index, images, service, clock);
    }

    /// <summary>Имитирует отмену загрузки по внутреннему тайм-ауту без отмены запроса страницы.</summary>
    private class ExpiredDownload : IAvatarReader
    {
        /// <inheritdoc />
        public Task<AvatarDownload> LoadAsync(string url, CancellationToken ct)
        {
            return Task.FromCanceled<AvatarDownload>(new CancellationToken(true));
        }
    }

    /// <summary>Управляет границей срока кэша.</summary>
    private class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        /// <inheritdoc />
        public override DateTimeOffset GetUtcNow()
        {
            return Now;
        }
    }
}
