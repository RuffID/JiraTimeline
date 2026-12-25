using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading.RateLimiting;
using JiraTimeline.Application;
using JiraTimeline.Application.Publishing;
using JiraTimeline.Export;
using JiraTimeline.Infrastructure.Jira;
using JiraTimeline.Infrastructure.Storage;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Serilog;

namespace JiraTimeline.Hosting;

/// <summary>Настраивает узел и разделяет конфигурацию интеграций и сайта.</summary>
public static class SiteRegistration
{
    /// <summary>Применяет настройки Serilog и исключает дубли диагностики опроса очереди из всех журналов.</summary>
    public static void ConfigureLogging(LoggerConfiguration log, IConfiguration configuration)
    {
        log.ReadFrom.Configuration(configuration).Filter.ByExcluding(WebhookQueueLog.IsDuplicate);
    }

    /// <summary>Локальный обязательный файл не попадает в сборку и публикацию.</summary>
    public static void AddTimeline(this WebApplicationBuilder builder)
    {
        builder.Configuration.AddJsonFile("Config/config.json", optional: false, reloadOnChange: false);
        builder.Host.UseSerilog((context, log) => ConfigureLogging(log, context.Configuration));

        IServiceCollection services = builder.Services;
        services.AddRazorPages();
        services.AddSignalR();
        services.AddAuthorization(options => options.AddPolicy(ReportHub.POLICY, policy => policy
            .RequireAuthenticatedUser()
            .RequireClaim(AdminCredentials.VERSION_CLAIM)
            .RequireAssertion(context => Dashboard.IsAdmin(context.User))));
        services.AddSingleton<IReportNotifier, ReportNotifier>();
        services.AddApplication();
        services.AddJira(builder.Configuration);
        services.AddSingleton(provider => new JiraWebhook(
            provider.GetRequiredService<IOptions<JiraOptions>>().Value.WebhookSecret));

        services.Configure<HostOptions>(options => options.ServicesStartConcurrently = false);
        services.AddStorage(builder.Configuration, builder.Environment.ContentRootPath);
        services.AddHostedService<SiteBindingService>();
        services.AddHostedService<SyncWorker>();
        services.AddHostedService<ScheduleWorker>();
        services.AddHostedService<WebhookWorker>();
        services.AddHostedService<ImageRefreshWorker>();

        services.AddAdmin(builder.Environment);
        ProxySettings proxy = builder.Configuration.GetSection("ForwardedHeaders").Get<ProxySettings>() ?? new();
        services.AddSingleton(proxy.Build());
    }

    /// <summary>Очередь общая для сайта, сценарии создаются на запрос или задание.</summary>
    private static void AddApplication(this IServiceCollection services)
    {
        services.AddSingleton<SyncQueue>();
        services.AddScoped<SyncService>();
        services.AddScoped<ScheduleService>();
        services.AddScoped<Dashboard>();
        services.AddScoped<ExportSelection>();
        services.AddScoped<ReportExport>();
        services.AddScoped<DetailsService>();
        services.AddScoped<DiscussionService>();
        services.AddScoped<ImageService>();
        services.AddScoped<ImageCatalog>();
    }

    /// <summary>Сохраняет ключи и версию сеансов вне статических файлов сайта.</summary>
    private static void AddSessionProtection(this IServiceCollection services, IWebHostEnvironment environment)
    {
        string name = environment.EnvironmentName;
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new InvalidOperationException("Недопустимое имя окружения для каталога ключей.");
        }

        DirectoryInfo directory;
        if (OperatingSystem.IsWindows())
        {
            directory = new DirectoryInfo(Path.Combine(environment.ContentRootPath, "keys-windows", name));
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            SecurityIdentifier user = identity.User ?? throw new InvalidOperationException("Не определён владелец ключей.");
            DirectorySecurity permissions = new();
            permissions.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            permissions.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            directory.Create(permissions);
        }
        else
        {
            const UnixFileMode OWNER_ONLY = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            directory = Directory.CreateDirectory(Path.Combine(environment.ContentRootPath, "keys-linux", name), OWNER_ONLY);
            directory.UnixFileMode = OWNER_ONLY;
        }

        IDataProtectionBuilder protection = services.AddDataProtection()
            .SetApplicationName($"JiraTimeline.{name}")
            .PersistKeysToFileSystem(directory);
        if (OperatingSystem.IsWindows())
        {
            protection.ProtectKeysWithDpapi();
        }

        services.AddSingleton(provider => new AdminSessionVersions(
            directory, provider.GetRequiredService<IDataProtectionProvider>()));
    }

    /// <summary>Настраивает вход администратора и ограничение попыток с одного адреса.</summary>
    private static void AddAdmin(this IServiceCollection services, IWebHostEnvironment environment)
    {
        services.AddSessionProtection(environment);
        services.AddSingleton(provider => new AdminCredentials(
            provider.GetRequiredService<IWebHostEnvironment>().ContentRootFileProvider,
            provider.GetRequiredService<AdminSessionVersions>(),
            provider.GetRequiredService<ILogger<AdminCredentials>>()));
        services.AddScoped(provider => Options.Create(provider.GetRequiredService<AdminCredentials>().Value));

        services.AddScoped<AdminSession>();
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
        {
            options.Cookie.Name = "JiraTimeline.Session";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.ExpireTimeSpan = TimeSpan.FromDays(14);
            options.SlidingExpiration = true;
            options.Events.OnValidatePrincipal = async context =>
            {
                AdminCredentials current = context.HttpContext.RequestServices.GetRequiredService<AdminCredentials>();
                TimeProvider clock = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>();
                DateTimeOffset? expires = context.Properties.ExpiresUtc;

                if (!current.Current(context.Principal) || !expires.HasValue || expires <= clock.GetUtcNow())
                {
                    context.RejectPrincipal();

                    // Обработчик мог запланировать продление до проверки версии.
                    await context.HttpContext.SignOutAsync(context.Scheme.Name);
                }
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
                if (context.GetEndpoint()?.Metadata.Contains(typeof(JiraWebhook)) == true)
                {
                    return RateLimitPartition.GetFixedWindowLimiter("jira:" + ip, _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 600,
                        Window = TimeSpan.FromMinutes(1)
                    });
                }

                return RateLimitPartition.GetFixedWindowLimiter(ip, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 8,
                    Window = TimeSpan.FromMinutes(1)
                });
            });
        });
    }

    /// <summary>Подключает общий контекст и обслуживание схемы до регистрации фоновых потребителей.</summary>
    public static void AddStorage(this IServiceCollection services, IConfiguration config, string contentRoot)
    {
        string connection = config.GetConnectionString("PostgreSQL")
            ?? throw new InvalidOperationException("Не задана ConnectionStrings.PostgreSQL.");
        DatabaseMaintenanceOptions settings = config.GetRequiredSection("DatabaseMaintenance")
            .Get<DatabaseMaintenanceOptions>()
            ?? throw new InvalidOperationException("Не настроено обслуживание PostgreSQL.");
        string directory = settings.ResolveDirectory(contentRoot);

        services.AddSingleton(TimeProvider.System);
        services.AddPostgreSql(connection, directory);
        services.AddScoped<SiteBinding>();
        services.AddScoped<IReportStore, ReportReader>();
        services.AddScoped<ICommentCache, CommentCacheService>();
        services.AddScoped<IWebhookInbox, WebhookService>();
        services.AddScoped<IReportPublisher, ReportPublisher>();
        services.AddScoped<IUserStore, ReportPublisher>();
        services.AddHostedService<DatabaseInitializationHostedService>();
    }
}
