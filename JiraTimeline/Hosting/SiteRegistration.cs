using System.Net.Http.Headers;
using System.Text;
using System.Threading.RateLimiting;
using EFCoreLibrary.Extensions;
using EFCoreLibrary.Maintenance.Abstractions;
using EFCoreLibrary.Maintenance.Extensions;
using EFCoreLibrary.Maintenance.PostgreSql.Providers;
using HttpClientLibrary.Abstractions;
using HttpClientLibrary.Clients;
using JiraTimeline.Application;
using JiraTimeline.Infrastructure.Jira;
using JiraTimeline.Infrastructure.Storage;
using JiraTimeline.Infrastructure.Storage.Startup;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Serilog;

namespace JiraTimeline.Hosting;

/// <summary>Настраивает узел и разделяет конфигурацию интеграций и сайта.</summary>
public static class SiteRegistration
{
    /// <summary>Локальный обязательный файл не попадает в сборку и публикацию.</summary>
    public static void AddTimeline(this WebApplicationBuilder builder)
    {
        builder.Configuration.AddJsonFile("Config/config.json", optional: false, reloadOnChange: false);
        builder.Host.UseSerilog((context, log) => log.ReadFrom.Configuration(context.Configuration));

        IServiceCollection services = builder.Services;
        services.AddRazorPages();
        services.AddSingleton<SyncQueue>();
        services.AddScoped<SyncService>();
        services.Configure<HostOptions>(options => options.ServicesStartConcurrently = false);
        services.AddStorage(builder.Configuration, builder.Environment.ContentRootPath);
        services.AddHostedService<SiteBindingService>();
        services.AddHostedService<SyncWorker>();
        services.AddScoped<IScheduleStore, ScheduleStore>();
        services.AddScoped<ScheduleService>();
        services.AddHostedService<ScheduleWorker>();
        services.AddScoped<Dashboard>();
        services.AddScoped<IDetailStore, DetailStore>();
        services.AddScoped<DetailsService>();
        services.AddScoped<DiscussionService>();
        services.AddAdmin();
        ProxySettings proxy = builder.Configuration.GetSection("ForwardedHeaders").Get<ProxySettings>() ?? new();
        services.AddSingleton(proxy.Build());
        services.AddJira(builder.Configuration);
    }

    /// <summary>Короткая серверная сессия и ограничение попыток входа с одного адреса.</summary>
    private static void AddAdmin(this IServiceCollection services)
    {
        services.AddSingleton(provider => new AdminCredentials(
            provider.GetRequiredService<IWebHostEnvironment>().ContentRootFileProvider,
            provider.GetRequiredService<ILogger<AdminCredentials>>()));
        services.AddScoped(provider => Options.Create(provider.GetRequiredService<AdminCredentials>().Value));

        services.AddScoped<AdminSession>();
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
        {
            options.Cookie.Name = "JiraTimeline.Session";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            options.SlidingExpiration = false;
            options.Events.OnValidatePrincipal = context =>
            {
                AdminCredentials current = context.HttpContext.RequestServices.GetRequiredService<AdminCredentials>();
                if (!current.Current(context.Principal))
                {
                    context.RejectPrincipal();
                }

                return Task.CompletedTask;
            };
        });
        services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        });
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                if (!HttpMethods.IsPost(context.Request.Method) || Dashboard.IsAdmin(context.User))
                {
                    return RateLimitPartition.GetNoLimiter("other");
                }

                string ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                return RateLimitPartition.GetFixedWindowLimiter(ip, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 8,
                    Window = TimeSpan.FromMinutes(1)
                });
            });
        });
    }

    /// <summary>Запрещает редиректы и логирование содержимого ответов Jira.</summary>
    private static void AddJira(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<JiraOptions>().Bind(config.GetRequiredSection("Jira"))
            .PostConfigure(value => value.Site = value.Site.ToLowerInvariant())
            .Validate(value => value.IsValid(), "Проверьте параметры Jira Cloud.").ValidateOnStart();

        services.AddHttpClient("Jira", (provider, http) =>
        {
            JiraOptions jira = provider.GetRequiredService<IOptions<JiraOptions>>().Value;
            string pair = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{jira.Email}:{jira.ApiToken}"));
            http.BaseAddress = jira.ApiBase();
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", pair);
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            http.Timeout = TimeSpan.FromSeconds(60);
        }).RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        });

        services.AddScoped<IHttpApiClient>(provider =>
        {
            HttpClient http = provider.GetRequiredService<IHttpClientFactory>().CreateClient("Jira");
            return new HttpApiClient(http, NullLogger<HttpApiClient>.Instance);
        });
        services.AddScoped<IJiraSource, JiraReader>();
        services.AddScoped<IDiscussionSource, DiscussionReader>();
        services.AddScoped<IImageSource, ImageReader>();
        services.AddScoped<ImageService>();
        services.AddHttpClient<IAvatarReader, AvatarReader>().RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false
            });
    }

    /// <summary>Подключает общий контекст и обслуживание схемы до регистрации фоновых потребителей.</summary>
    public static void AddStorage(this IServiceCollection services, IConfiguration config, string contentRoot)
    {
        string connection = config.GetConnectionString("PostgreSQL")
            ?? throw new InvalidOperationException("Не задана ConnectionStrings.PostgreSQL.");
        string configured = PostgreSqlConnection.Configure(connection);
        DatabaseMaintenanceOptions settings = config.GetRequiredSection("DatabaseMaintenance")
            .Get<DatabaseMaintenanceOptions>()
            ?? throw new InvalidOperationException("Не настроено обслуживание PostgreSQL.");
        string directory = settings.ResolveDirectory(contentRoot);

        services.AddDbContext<TimelineContext>(options => options.UseNpgsql(configured));
        services.AddEfCoreContext<TimelineContext, TimelineContext>();
        services.AddEfCoreBaseRepositories<TimelineContext>();
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<SiteBinding>();
        services.AddScoped<ProfileWriter>();
        services.AddScoped<CatalogReader>();
        services.AddScoped<IReportStore, ReportStore>();
        services.AddScoped<IUserStore, ReportStore>();
        services.AddScoped<IIconStore, IconStore>();
        services.AddRelationalMaintenance<TimelineContext>();
        services.AddScoped<IPostgresTools, PostgresTools>();
        services.AddScoped(provider => new MaintenanceRuntime(directory, provider.GetRequiredService<IPostgresTools>()));
        services.AddScoped<IDatabaseMaintenanceProvider<TimelineContext>>(provider =>
            new PostgreSqlMaintenanceProvider<TimelineContext>(
                provider.GetRequiredService<IRelationalMigrationOperations<TimelineContext>>(),
                provider.GetRequiredService<IDatabaseCommands>(),
                provider.GetRequiredService<MaintenanceRuntime>().Options,
                provider.GetRequiredService<IBackupProcessRunner>()));
        services.AddScoped<DatabaseStartupInitializer>();
        services.AddHostedService<DatabaseInitializationHostedService>();
    }
}
