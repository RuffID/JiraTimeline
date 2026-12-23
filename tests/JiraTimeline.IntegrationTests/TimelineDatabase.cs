using JiraTimeline.Application;
using JiraTimeline.Application.Publishing;
using JiraTimeline.Hosting;
using JiraTimeline.Infrastructure.Jira;
using JiraTimeline.Infrastructure.Storage;
using JiraTimeline.Infrastructure.Storage.Startup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace JiraTimeline.IntegrationTests;

/// <summary>Создаёт независимую БД в контейнере и выдаёт новый контекст для каждой операции.</summary>
public class TimelineDatabase : TimeProvider, IAsyncDisposable
{
    private readonly ServiceProvider _services;

    /// <summary>Регистрирует реальные хранилища без запуска обслуживающих процессов.</summary>
    public TimelineDatabase(PostgresFixture fixture, IReportNotifier? notifier = null)
    {
        NpgsqlConnectionStringBuilder connection = new(fixture.Connection)
        {
            Database = $"test_{Guid.NewGuid():N}",
            Pooling = false
        };
        IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:PostgreSQL"] = connection.ConnectionString,
            ["DatabaseMaintenance:BackupDirectory"] = "unused"
        }).Build();

        ServiceCollection services = new();
        services.AddLogging();
        services.AddStorage(config, AppContext.BaseDirectory);
        services.RemoveAll<IPostgresTools>();
        services.AddScoped<IPostgresTools>(_ => throw new InvalidOperationException("Обслуживание запрещено."));
        services.AddSingleton<TimeProvider>(this);
        if (notifier is not null)
        {
            services.AddSingleton(notifier);
        }

        _services = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
    }

    public DateTimeOffset Now { get; set; } = new(2026, 3, 5, 9, 0, 0, TimeSpan.Zero);

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow()
    {
        return Now;
    }

    /// <summary>Применяет миграции и привязывает чистую базу к синтетическому сайту.</summary>
    public async Task InitializeAsync(string site)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;

        await RunAsync<TimelineContext>(context => context.Database.MigrateAsync(ct));
        SiteBindingService binding = new(_services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new JiraOptions { Site = site }));

        await binding.StartAsync(ct);
        await binding.StopAsync(ct);
    }

    /// <summary>Выполняет запись в отдельной области DI.</summary>
    public async Task RunAsync<T>(Func<T, Task> action) where T : notnull
    {
        await using AsyncServiceScope scope = _services.CreateAsyncScope();

        await action(scope.ServiceProvider.GetRequiredService<T>());
    }

    /// <summary>Читает данные независимо от отслеживаемых при записи сущностей.</summary>
    public async Task<TResult> ReadAsync<T, TResult>(Func<T, Task<TResult>> read) where T : notnull
    {
        await using AsyncServiceScope scope = _services.CreateAsyncScope();

        return await read(scope.ServiceProvider.GetRequiredService<T>());
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        return _services.DisposeAsync();
    }
}
