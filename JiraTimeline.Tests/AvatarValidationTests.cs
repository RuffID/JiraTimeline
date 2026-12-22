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

        // Act
        Avatar? first = await service.AvatarAsync(admin, "id", ct);
        clock.Now = clock.Now.AddMinutes(9);
        Avatar? cached = await service.AvatarAsync(admin, "id", ct);

        // Assert
        Assert.Equal(keep, first == saved);
        Assert.Same(first, cached);
        Assert.Single(transport.Paths);

        // Act
        clock.Now = clock.Now.AddMinutes(1);
        await service.AvatarAsync(admin, "id", ct);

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
