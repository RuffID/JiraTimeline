using System.Security.Cryptography;
using JiraTimeline.Hosting;
using JiraTimeline.Pages;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using Xunit;

namespace JiraTimeline.Tests.Web;

/// <summary>Проверяет срок действия и отзыв сеансов на отдельных запросах без запуска сайта.</summary>
public class CookieTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private static readonly DateTimeOffset START = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Пересоздание контейнера с прежней парой сохраняет версию сеансов.</summary>
    [Fact]
    public async Task KeepsVersionAcrossRestarts()
    {
        // Arrange
        string version;
        await using (PageServices first = new(root: _root))
        {
            version = first.Services.GetRequiredService<AdminCredentials>().Value.Version;
        }

        // Act
        await using PageServices second = new(root: _root);
        string current = second.Services.GetRequiredService<AdminCredentials>().Value.Version;

        // Assert
        Assert.Equal(version, current);
    }

    /// <summary>Флажок не позволяет сохранить вход при неверном пароле.</summary>
    [Fact]
    public async Task NeverRemembersFailedLogin()
    {
        // Arrange
        await using PageServices setup = new();
        LoginModel page = setup.Page<LoginModel>(null);

        // Act
        int? status = (await page.OnPostLoginAsync("demo", "incorrect", true)).StatusCode;

        // Assert
        Assert.Equal(StatusCodes.Status401Unauthorized, status);
        Assert.False(page.Response.Headers.ContainsKey("Set-Cookie"));
    }

    /// <summary>Без флажка браузер получает сессионную cookie с жёсткой границей в восемь часов.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public async Task ExpiresEvenWhenActive(bool? rememberMe)
    {
        // Arrange
        await using PageServices setup = new();
        SetCookieHeaderValue cookie = await LoginAsync(setup, rememberMe);

        // Act
        var active = await RequestAsync(setup, cookie, START.AddHours(5));
        var boundary = await RequestAsync(setup, cookie, START.AddHours(8));
        var expired = await RequestAsync(setup, cookie, START.AddHours(9));

        // Assert
        Assert.Null(cookie.Expires);
        Assert.True(active.Result.Succeeded);
        Assert.False(active.Result.Properties?.IsPersistent);
        Assert.False(active.Result.Properties?.AllowRefresh);
        Assert.Equal(START, active.Result.Properties?.IssuedUtc);
        Assert.Equal(START.AddHours(8), active.Result.Properties?.ExpiresUtc);
        Assert.Empty(active.Cookies);
        Assert.False(boundary.Result.Succeeded);
        Assert.False(expired.Result.Succeeded);
        Assert.Empty(expired.Cookies);
    }

    /// <summary>Проверяет реальную cookie после перезапуска, оба продления и истечение старого билета.</summary>
    [Fact]
    public async Task RenewsRememberedCookieOnlyAfterHalfLife()
    {
        // Arrange
        SetCookieHeaderValue cookie;
        await using (PageServices first = new(root: _root))
        {
            cookie = await LoginAsync(first, true);
        }

        await using PageServices setup = new(root: _root);

        // Act
        var early = await RequestAsync(setup, cookie, START.AddDays(6));
        var half = await RequestAsync(setup, cookie, START.AddDays(7));
        var late = await RequestAsync(setup, cookie, START.AddDays(8));

        // Assert
        Assert.Equal(START.AddDays(14), cookie.Expires);
        Assert.True(early.Result.Succeeded);
        Assert.True(early.Result.Properties?.IsPersistent);
        Assert.True(early.Result.Properties?.AllowRefresh);
        Assert.Empty(early.Cookies);
        Assert.True(half.Result.Succeeded);
        Assert.Empty(half.Cookies);
        Assert.True(late.Result.Succeeded);
        SetCookieHeaderValue renewed = Assert.Single(late.Cookies);
        Assert.Equal(START.AddDays(22), renewed.Expires);

        // Act
        var idle = await RequestAsync(setup, cookie, START.AddDays(15));
        var active = await RequestAsync(setup, renewed, START.AddDays(16));

        // Assert
        Assert.False(idle.Result.Succeeded);
        Assert.Empty(idle.Cookies);
        Assert.True(active.Result.Succeeded);
        Assert.Equal(START.AddDays(8), active.Result.Properties?.IssuedUtc);
        Assert.Equal(START.AddDays(30), Assert.Single(active.Cookies).Expires);
    }

    /// <summary>Смена и возврат пароля между запусками отзывают оба вида билетов до отправки продления.</summary>
    [Theory]
    [InlineData(false, 5)]
    [InlineData(true, 192)]
    public async Task NeverRenewsRevokedCookie(bool rememberMe, int hours)
    {
        // Arrange
        SetCookieHeaderValue cookie;
        await using (PageServices first = new(root: _root))
        {
            cookie = await LoginAsync(first, rememberMe);
        }

        DateTimeOffset now = START.AddHours(hours);

        // Act
        await using (PageServices changed = new(root: _root, password: "Another2!password"))
        {
            var rejected = await RequestAsync(changed, cookie, now);

            // Assert
            Assert.False(rejected.Result.Succeeded);
            Assert.Equal(DateTimeOffset.UnixEpoch, Assert.Single(rejected.Cookies).Expires);
        }

        // Act
        await using PageServices restored = new(root: _root);
        var previous = await RequestAsync(restored, cookie, now);

        // Assert
        Assert.False(previous.Result.Succeeded);
        Assert.Equal(DateTimeOffset.UnixEpoch, Assert.Single(previous.Cookies).Expires);
    }

    /// <summary>Под одним корнем окружения не принимают чужие билеты и не сбрасывают соседние сеансы.</summary>
    [Fact]
    public async Task IsolatesEnvironments()
    {
        // Arrange
        SetCookieHeaderValue cookie;
        await using (PageServices first = new(root: _root))
        {
            cookie = await LoginAsync(first, true);
        }

        // Act
        await using PageServices staging = new(root: _root, environment: "Staging");
        var foreign = await RequestAsync(staging, cookie, START.AddHours(1));
        await using PageServices production = new(root: _root);
        var own = await RequestAsync(production, cookie, START.AddHours(1));

        // Assert
        Assert.False(foreign.Result.Succeeded);
        Assert.Empty(foreign.Cookies);
        Assert.True(own.Result.Succeeded);
    }

    /// <summary>Испорченная версия не заменяется автоматически и блокирует выдачу новых сеансов.</summary>
    [Fact]
    public async Task RejectsDamagedState()
    {
        // Arrange
        await using (PageServices first = new(root: _root))
        {
            await LoginAsync(first, true);
        }

        FileInfo state = Assert.Single(_root.GetFiles("admin-sessions.bin", SearchOption.AllDirectories));
        byte[] damaged = [1, 2, 3];
        await File.WriteAllBytesAsync(state.FullName, damaged, TestContext.Current.CancellationToken);
        await using PageServices second = new(root: _root);

        // Act
        Exception? error = Record.Exception(() => second.Services.GetRequiredService<AdminCredentials>());

        // Assert
        Assert.IsType<CryptographicException>(error);
        Assert.Equal(damaged, await File.ReadAllBytesAsync(state.FullName, TestContext.Current.CancellationToken));
    }

    /// <summary>Выдаёт cookie через обработчик страницы с выбранным значением флажка.</summary>
    private static async Task<SetCookieHeaderValue> LoginAsync(PageServices setup, bool? rememberMe)
    {
        setup.Clock.Now = START;
        LoginModel page = setup.Page<LoginModel>(null);

        if (rememberMe.HasValue)
        {
            await page.OnPostLoginAsync("demo", PageServices.ADMIN_PASSWORD, rememberMe.Value);
        }
        else
        {
            await page.OnPostLoginAsync("demo", PageServices.ADMIN_PASSWORD);
        }

        return Assert.Single(page.Response.GetTypedHeaders().SetCookie);
    }

    /// <summary>Пропускает билет через штатную схему и завершает отложенную выдачу cookie.</summary>
    private static async Task<(AuthenticateResult Result, IList<SetCookieHeaderValue> Cookies)> RequestAsync(
        PageServices setup, SetCookieHeaderValue cookie, DateTimeOffset now)
    {
        setup.Clock.Now = now;
        HttpContext context = setup.Page<LoginModel>(null).HttpContext;
        ResponseFeature response = new();
        context.Features.Set<IHttpResponseFeature>(response);
        context.Request.Headers.Cookie = $"{cookie.Name}={cookie.Value}";

        AuthenticateResult result = await context.AuthenticateAsync();
        await response.StartAsync();

        return (result, context.Response.GetTypedHeaders().SetCookie);
    }

    /// <summary>Воспроизводит вызов OnStarting сервером при отправке заголовков ответа.</summary>
    private class ResponseFeature : HttpResponseFeature
    {
        private readonly Stack<Func<Task>> _callbacks = new();

        /// <inheritdoc />
        public override void OnStarting(Func<object, Task> callback, object state)
        {
            _callbacks.Push(() => callback(state));
        }

        /// <summary>Выполняет зарегистрированные обработчики в обратном порядке.</summary>
        public async Task StartAsync()
        {
            foreach (Func<Task> callback in _callbacks)
            {
                await callback();
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _root.Delete(recursive: true);
    }
}
