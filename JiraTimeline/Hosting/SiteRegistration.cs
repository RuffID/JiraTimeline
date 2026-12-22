using System.Threading.RateLimiting;
using JiraTimeline.Application;
using JiraTimeline.Application.Publishing;
using JiraTimeline.Infrastructure.Jira;
using JiraTimeline.Infrastructure.Storage;
using Microsoft.AspNetCore.Authentication.Cookies;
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
        services.AddApplication();
        services.AddJira(builder.Configuration);

        services.Configure<HostOptions>(options => options.ServicesStartConcurrently = false);
        services.AddStorage(builder.Configuration, builder.Environment.ContentRootPath);
        services.AddHostedService<SiteBindingService>();
        services.AddHostedService<SyncWorker>();
        services.AddHostedService<ScheduleWorker>();

        services.AddAdmin();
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
        services.AddScoped<DetailsService>();
        services.AddScoped<DiscussionService>();
        services.AddScoped<ImageService>();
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
        services.AddScoped<IReportPublisher, ReportPublisher>();
        services.AddScoped<IUserStore, ReportPublisher>();
        services.AddHostedService<DatabaseInitializationHostedService>();
    }
}
