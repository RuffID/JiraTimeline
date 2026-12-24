using System.Security.Claims;
using System.Text;
using System.Text.Json;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Application.Publishing;
using JiraTimeline.Domain;
using JiraTimeline.Hosting;
using JiraTimeline.Infrastructure.Storage.Startup;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace JiraTimeline.Tests.Web;

/// <summary>Создаёт штатные регистрации сайта без хоста и заменяет ввод-вывод для вызовов страниц.</summary>
internal class PageServices : IAsyncDisposable, IScheduleStore
{
    public const string ADMIN_PASSWORD = "Synthetic1!password";
    private readonly ServiceProvider _provider;
    private readonly AsyncServiceScope _scope;
    private readonly List<AsyncServiceScope> _requests = [];
    private readonly ConfigurationManager _config;
    private readonly DirectoryInfo? _temporaryRoot;

    public ReportStoreStub Reports { get; } = new();
    public DiscussionStoreStub Details { get; } = new();
    public ImageClient Transport { get; }
    public IconStoreStub Clock { get; } = new();
    public ImageIndexStub ImageIndex { get; } = new();
    public DailySchedule Schedule { get; private set; } = new(false, new TimeOnly(3, 0), null);
    public DateOnly? Attempt { get; private set; }
    public IServiceProvider Services => _scope.ServiceProvider;
    public SyncQueue Queue => Services.GetRequiredService<SyncQueue>();

    /// <summary>Изолирует файлы узла во временном каталоге, который можно сохранить между запусками.</summary>
    public PageServices(bool replaceStores = true, ImageClient? transport = null,
        DirectoryInfo? root = null, string password = ADMIN_PASSWORD, string environment = "Production",
        IWebhookInbox? inbox = null)
    {
        Transport = transport ?? new ImageClient();
        if (root is null)
        {
            _temporaryRoot = Directory.CreateTempSubdirectory();
            root = _temporaryRoot;
        }

        WebApplicationBuilder builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(SiteRegistration).Assembly.GetName().Name,
            EnvironmentName = environment,
            ContentRootPath = root.FullName
        });
        Settings files = new(password);
        builder.Environment.ContentRootFileProvider = files;
        _config = builder.Configuration;
        _config.Sources.Clear();
        _config.SetFileProvider(files);
        builder.AddTimeline();

        IServiceCollection services = builder.Services;
        if (_temporaryRoot is not null)
        {
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
        }

        services.RemoveAll<IPostgresTools>();
        services.AddScoped<IPostgresTools>(_ => throw new InvalidOperationException("Обслуживание запрещено."));

        if (replaceStores)
        {
            if (inbox is not null)
            {
                services.AddSingleton(inbox);
            }

            services.AddSingleton<IReportStore>(Reports);
            services.AddSingleton<IReportPublisher>(Reports);
            services.AddSingleton<IScheduleStore>(this);
            services.AddSingleton<IDetailStore>(Details);
            services.AddSingleton<ICommentCache>(Details);
            services.AddSingleton<IUserStore>(Details);
            services.AddSingleton<IIconStore, IconStoreStub>();
            services.AddSingleton<IImageIndex>(ImageIndex);
            services.AddSingleton<TimeProvider>(Clock);
            services.AddSingleton<IHttpClientFactory>(Transport);
        }

        _provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
        _scope = _provider.CreateAsyncScope();
    }

    /// <summary>Создаёт обработчик с отдельным запросом от гостя или выбранного пользователя.</summary>
    public T Page<T>(string? user = "bootstrap") where T : PageModel
    {
        AsyncServiceScope request = _provider.CreateAsyncScope();
        _requests.Add(request);
        DefaultHttpContext context = new() { RequestServices = request.ServiceProvider };
        context.Request.Scheme = "https";

        if (user is not null)
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user)], "Cookies"));
        }

        T page = ActivatorUtilities.CreateInstance<T>(context.RequestServices);
        page.PageContext = new PageContext { HttpContext = context };

        return page;
    }

    /// <inheritdoc />
    public Task<DailySchedule> ReadAsync(CancellationToken ct)
    {
        return Task.FromResult(Schedule);
    }

    /// <inheritdoc />
    public Task SaveAsync(bool enabled, TimeOnly time, CancellationToken ct)
    {
        Schedule = new DailySchedule(enabled, time, null);

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task MarkAsync(DateOnly date, CancellationToken ct)
    {
        Attempt = date;

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        foreach (AsyncServiceScope request in _requests)
        {
            await request.DisposeAsync();
        }

        await _scope.DisposeAsync();
        await _provider.DisposeAsync();
        ((IDisposable)_config).Dispose();
        Transport.Dispose();
        _temporaryRoot?.Delete(recursive: true);
    }

    /// <summary>Предоставляет единственный файл конфигурации без доступа к диску.</summary>
    private class Settings(string password) : IFileProvider, IFileInfo
    {
        private readonly string _json = $$"""
            {
              "Bootstrap": { "Login": "demo", "Password": {{JsonSerializer.Serialize(password)}} },
              "Jira": { "Site": "https://Example.atlassian.net", "Email": "demo@example.invalid",
                        "ApiToken": "fake", "WebhookSecret": "synthetic-secret" },
              "ConnectionStrings": { "PostgreSQL": "Host=localhost;Port=5432;Database=offline;Username=fixture;Password=fake" },
              "DatabaseMaintenance": { "BackupDirectory": "unused" }
            }
            """;

        public bool Exists => true;
        public long Length => Encoding.UTF8.GetByteCount(_json);
        public string? PhysicalPath => null;
        public string Name => "config.json";
        public DateTimeOffset LastModified => DateTimeOffset.UnixEpoch;
        public bool IsDirectory => false;

        /// <inheritdoc />
        public Stream CreateReadStream()
        {
            return new MemoryStream(Encoding.UTF8.GetBytes(_json));
        }

        /// <inheritdoc />
        public IChangeToken Watch(string filter)
        {
            return NullChangeToken.Singleton;
        }

        /// <inheritdoc />
        public IFileInfo GetFileInfo(string subpath)
        {
            if (subpath != "Config/config.json")
            {
                return new NotFoundFileInfo(subpath);
            }

            return this;
        }

        /// <inheritdoc />
        public IDirectoryContents GetDirectoryContents(string subpath)
        {
            return NotFoundDirectoryContents.Singleton;
        }
    }
}
