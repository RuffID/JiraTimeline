using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using JiraTimeline.Application;
using JiraTimeline.Application.Publishing;
using JiraTimeline.Hosting;
using JiraTimeline.Infrastructure.Storage;
using JiraTimeline.Infrastructure.Storage.UnitOfWork;
using JiraTimeline.Pages;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Xunit;

namespace JiraTimeline.Tests.Web;

/// <summary>Проверяет штатный граф зависимостей, защиту сеанса и лимит попыток входа.</summary>
public class RegistrationTests
{
    /// <summary>Пропускает на хаб только аутентифицированного администратора с версией сеанса.</summary>
    [Fact]
    public async Task RestrictsReportNotificationsToAdminSessions()
    {
        // Arrange
        await using PageServices setup = new();
        IAuthorizationService auth = setup.Services.GetRequiredService<IAuthorizationService>();
        ClaimsPrincipal admin = setup.Page<IndexModel>().User;
        ClaimsPrincipal other = setup.Page<IndexModel>("other").User;
        string version = setup.Services.GetRequiredService<AdminCredentials>().Value.Version;
        Claim claim = new(AdminCredentials.VERSION_CLAIM, version);

        // Act
        AuthorizationResult missing = await auth.AuthorizeAsync(admin, null, ReportHub.POLICY);
        ((ClaimsIdentity)admin.Identity!).AddClaim(claim);
        ((ClaimsIdentity)other.Identity!).AddClaim(claim);
        AuthorizationResult allowed = await auth.AuthorizeAsync(admin, null, ReportHub.POLICY);
        AuthorizationResult forbidden = await auth.AuthorizeAsync(other, null, ReportHub.POLICY);
        AuthorizationResult guest = await auth.AuthorizeAsync(new ClaimsPrincipal(), null, ReportHub.POLICY);

        // Assert
        Assert.False(missing.Succeeded);
        Assert.False(forbidden.Succeeded);
        Assert.False(guest.Succeeded);
        Assert.True(allowed.Succeeded);
        Assert.IsType<ReportNotifier>(setup.Services.GetRequiredService<IReportNotifier>());
        Assert.Equal(ReportHub.POLICY, Assert.Single(typeof(ReportHub)
            .GetCustomAttributes(typeof(AuthorizeAttribute), false).Cast<AuthorizeAttribute>()).Policy);
    }

    /// <summary>Проверяет порядок фоновых служб и создание клиентов без подключения к сети.</summary>
    [Fact]
    public async Task ResolvesProductionServicesOffline()
    {
        // Arrange
        await using PageServices setup = new(false);
        IServiceProvider services = setup.Services;

        // Act
        IHostedService[] workers = services.GetServices<IHostedService>().ToArray();
        using HttpClient client = services.GetRequiredService<IHttpClientFactory>().CreateClient("Jira");
        IndexModel page = setup.Page<IndexModel>();

        // Assert
        Assert.IsType<PageResult>(page.OnGet());
        Assert.IsType<ReportReader>(services.GetRequiredService<IReportStore>());
        Assert.IsType<ReportStore>(services.GetRequiredService<IReportQueries>());
        Assert.IsType<SiteRegistry>(services.GetRequiredService<ISiteRegistry>());
        Assert.NotNull(services.GetRequiredService<SiteBinding>());
        Assert.IsType<ReportPublisher>(services.GetRequiredService<IReportPublisher>());
        Assert.IsType<ReportPublisher>(services.GetRequiredService<IUserStore>());
        Assert.IsType<TimelineUnitOfWork>(services.GetRequiredService<IUnitOfWorkScope>());
        Assert.IsType<ReportWriter>(services.GetRequiredService<IReportWriter>());
        Assert.IsType<ProfileWriter>(services.GetRequiredService<IProfileWriter>());
        Assert.IsType<SyncService>(services.GetRequiredService<SyncService>());
        Assert.IsType<ScheduleStore>(services.GetRequiredService<IScheduleStore>());
        Assert.IsType<DetailStore>(services.GetRequiredService<IDetailStore>());
        Assert.IsType<ImageIndex>(services.GetRequiredService<IImageIndex>());
        Assert.IsType<CommentCacheService>(services.GetRequiredService<ICommentCache>());
        Assert.IsType<CommentCache>(services.GetRequiredService<ICommentRepository>());
        Assert.False(services.GetRequiredService<IOptions<HostOptions>>().Value.ServicesStartConcurrently);
        Assert.Collection(workers.Where(worker => worker.GetType().Assembly == typeof(SiteRegistration).Assembly),
            item => Assert.IsType<DatabaseInitializationHostedService>(item),
            item => Assert.IsType<SiteBindingService>(item),
            item => Assert.IsType<SyncWorker>(item),
            item => Assert.IsType<ScheduleWorker>(item),
            item => Assert.IsType<WebhookWorker>(item),
            item => Assert.IsType<ImageRefreshWorker>(item));
        Assert.IsType<WebhookService>(services.GetRequiredService<IWebhookInbox>());
        Assert.IsType<WebhookInbox>(services.GetRequiredService<IWebhookStore>());
        Assert.Equal("https://example.atlassian.net/rest/api/3/", client.BaseAddress?.AbsoluteUri);
        Assert.Equal("Basic", client.DefaultRequestHeaders.Authorization?.Scheme);
        Assert.Equal("application/json", Assert.Single(client.DefaultRequestHeaders.Accept).MediaType);
        Assert.Equal(TimeSpan.FromSeconds(60), client.Timeout);
    }

    /// <summary>Проверяет выдачу защищённой cookie, версию учётных данных и удаление cookie при выходе.</summary>
    [Fact]
    public async Task IssuesAdminCookieAndSignsOut()
    {
        // Arrange
        await using PageServices setup = new();
        LoginModel login = setup.Page<LoginModel>(null);
        CookieAuthenticationOptions options = setup.Services
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get("Cookies");

        // Act
        IActionResult initial = login.OnGet();
        JsonResult rejected = await login.OnPostLoginAsync("demo", "incorrect");

        // Assert
        Assert.IsType<PageResult>(initial);
        Assert.Equal(401, rejected.StatusCode);
        Assert.Equal(0, login.Response.Headers.SetCookie.Count);

        // Act
        JsonResult accepted = await login.OnPostLoginAsync("demo", PageServices.ADMIN_PASSWORD);

        // Assert
        Assert.Null(accepted.StatusCode);
        SetCookieHeaderValue cookie = SetCookieHeaderValue.Parse(Assert.Single(login.Response.Headers.SetCookie));
        Assert.Equal("JiraTimeline.Session", cookie.Name.Value);
        Assert.True(cookie.HttpOnly);
        Assert.True(cookie.Secure);
        Assert.Equal(Microsoft.Net.Http.Headers.SameSiteMode.Strict, cookie.SameSite);
        AuthenticationTicket? ticket = options.TicketDataFormat.Unprotect(cookie.Value.Value);
        Assert.NotNull(ticket);
        Assert.True(Dashboard.IsAdmin(ticket.Principal));
        Assert.True(setup.Services.GetRequiredService<AdminCredentials>().Current(ticket.Principal));
        Assert.Equal(TimeSpan.FromHours(8), ticket.Properties.ExpiresUtc - ticket.Properties.IssuedUtc);

        // Act
        IndexModel index = setup.Page<IndexModel>();
        index.HttpContext.User = ticket.Principal;
        JsonResult logout = await index.OnPostLogoutAsync();

        // Assert
        Assert.Null(logout.StatusCode);
        Assert.Contains("expires=Thu, 01 Jan 1970", Assert.Single(index.Response.Headers.SetCookie));
        Assert.Equal("/Index", Assert.IsType<RedirectToPageResult>(setup.Page<LoginModel>().OnGet()).PageName);
    }

    /// <summary>Проверяет запрет устаревшего билета при повторной проверке сеанса.</summary>
    [Fact]
    public async Task RejectsObsoleteTicket()
    {
        // Arrange
        await using PageServices setup = new();
        IndexModel page = setup.Page<IndexModel>();
        CookieAuthenticationOptions options = setup.Services
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get("Cookies");
        AuthenticationScheme scheme = new("Cookies", null, typeof(CookieAuthenticationHandler));
        ClaimsPrincipal principal = page.User;
        AuthenticationTicket ticket = new(principal, "Cookies");
        CookieValidatePrincipalContext validation = new(page.HttpContext, scheme, options, ticket);

        // Act
        await options.Events.ValidatePrincipal(validation);

        // Assert
        Assert.Null(validation.Principal);
    }

    /// <summary>Девятая попытка входа ограничивается только для этого адреса и не мешает чтению.</summary>
    [Fact]
    public async Task LimitsAnonymousPostsPerAddress()
    {
        // Arrange
        await using PageServices setup = new();
        RateLimiterOptions options = setup.Services.GetRequiredService<IOptions<RateLimiterOptions>>().Value;
        using PartitionedRateLimiter<HttpContext> limiter = options.GlobalLimiter ?? throw new InvalidOperationException();
        HttpContext guest = setup.Page<LoginModel>(null).HttpContext;
        guest.Request.Method = HttpMethods.Post;
        guest.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1");

        // Act
        bool[] attempts = Enumerable.Range(0, 9).Select(_ =>
        {
            using RateLimitLease lease = limiter.AttemptAcquire(guest);

            return lease.IsAcquired;
        }).ToArray();
        guest.Request.Method = HttpMethods.Get;
        using RateLimitLease read = limiter.AttemptAcquire(guest);
        guest.Request.Method = HttpMethods.Post;
        guest.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.2");
        using RateLimitLease other = limiter.AttemptAcquire(guest);
        guest.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1");
        Routes routes = new(setup.Services);
        JiraWebhook.Map(routes);
        RouteEndpoint endpoint = Assert.IsType<RouteEndpoint>(Assert.Single(routes.DataSources.SelectMany(source => source.Endpoints)));
        guest.SetEndpoint(endpoint);
        using RateLimitLease webhook = limiter.AttemptAcquire(guest);
        guest.SetEndpoint(null);
        using RateLimitLease login = limiter.AttemptAcquire(guest);

        // Assert
        Assert.Equal(429, options.RejectionStatusCode);
        Assert.All(attempts.Take(8), Assert.True);
        Assert.False(attempts[8]);
        Assert.True(read.IsAcquired);
        Assert.True(other.IsAcquired);
        Assert.Equal("/api/webhooks/jira", endpoint.RoutePattern.RawText);
        Assert.Equal("POST", Assert.Single(endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods));
        Assert.True(webhook.IsAcquired);
        Assert.False(login.IsAcquired);
    }

    /// <summary>Строит метаданные Minimal API без хоста и сетевого транспорта.</summary>
    private class Routes(IServiceProvider services) : IEndpointRouteBuilder
    {
        public IServiceProvider ServiceProvider { get; } = services;
        public ICollection<EndpointDataSource> DataSources { get; } = [];

        /// <inheritdoc />
        public IApplicationBuilder CreateApplicationBuilder()
        {
            return new ApplicationBuilder(ServiceProvider);
        }
    }
}
