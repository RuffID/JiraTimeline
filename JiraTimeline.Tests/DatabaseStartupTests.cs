using System.Data.Common;
using EFCoreLibrary.Maintenance.Abstractions;
using EFCoreLibrary.Maintenance.Coordination;
using EFCoreLibrary.Maintenance.Errors;
using EFCoreLibrary.Maintenance.Models;
using EFCoreLibrary.Maintenance.Options;
using JiraTimeline.Hosting;
using JiraTimeline.Infrastructure.Storage;
using JiraTimeline.Infrastructure.Storage.Startup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;

namespace JiraTimeline.Tests;

/// <summary>Проверяет штатный координатор DLL с подставными операциями PostgreSQL и EF.</summary>
public class DatabaseStartupTests
{
    private const string CONNECTION = "Host=localhost;Port=5432;Database=offline;Username=fixture;Password=fake";

    /// <summary>Проверяет реальную регистрацию провайдера и параметры без открытия подключения.</summary>
    [Fact]
    public async Task ResolvesPostgresMaintenanceOffline()
    {
        // Arrange
        await using ServiceProvider services = BuildServices();
        await using AsyncServiceScope scope = services.CreateAsyncScope();
        MaintenanceRuntime runtime = scope.ServiceProvider.GetRequiredService<MaintenanceRuntime>();

        // Act
        await runtime.PrepareAsync(TestContext.Current.CancellationToken);
        IDatabaseMaintenance<TimelineContext> maintenance =
            scope.ServiceProvider.GetRequiredService<IDatabaseMaintenance<TimelineContext>>();
        IRelationalMigrationOperations<TimelineContext> migration =
            scope.ServiceProvider.GetRequiredService<IRelationalMigrationOperations<TimelineContext>>();
        NpgsqlConnectionStringBuilder settings = new(migration.Connection.ConnectionString);
        DumpOptions options = runtime.Options;

        // Assert
        Assert.Equal("postgresql", maintenance.Capabilities.Provider);
        Assert.True(maintenance.Capabilities.UsesExternalProcess);
        Assert.Equal(SslMode.Disable, settings.SslMode);
        Assert.True(settings.ShouldSerialize("SSL Mode"));
        Assert.Equal("18", options.ExpectedServerSeries);
        Assert.True(Path.IsPathFullyQualified(options.BackupDirectory));
        Assert.IsType<DatabaseInitializationHostedService>(services.GetRequiredService<IHostedService>());
    }

    /// <summary>Отдельно проверяет отсутствие базы, ожидающие миграции и повторный запуск.</summary>
    [Theory]
    [InlineData(false, true, "create,migrate", "Initialized")]
    [InlineData(true, true, "backup,migrate", "Migrated")]
    [InlineData(true, false, "", "Unchanged")]
    public async Task PreparesSchemaBeforeReturning(bool exists, bool pending, string expected, string outcome)
    {
        // Arrange
        Operations operations = new() { Exists = exists, Pending = pending };
        await using ServiceProvider services = BuildServices(operations);
        IHostedService startup = services.GetRequiredService<IHostedService>();

        // Act
        await startup.StartAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(expected, string.Join(",", operations.Steps));
        Assert.False(operations.Pending);
        string completed = Assert.Single(operations.Messages,
            message => message.StartsWith("Подготовка PostgreSQL завершена", StringComparison.Ordinal));
        Assert.Contains(outcome, completed);
        Assert.Equal(completed, operations.Messages.Last());
        Assert.Equal(!exists, operations.Messages.Any(message => message.Contains("Начато создание")));
        if (pending)
        {
            Assert.Contains("InitialTimeline", completed);
            Assert.Contains("AddProjectCatalog", completed);
        }
    }

    /// <summary>Только отсутствие БД разрешает создание. Нельзя публиковать внутреннюю ошибку или успех.</summary>
    [Theory]
    [InlineData(MaintenanceError.AuthenticationFailed, "")]
    [InlineData(MaintenanceError.PermissionDenied, "")]
    [InlineData(MaintenanceError.ConnectionFailed, "")]
    [InlineData(MaintenanceError.UnsupportedCapability, "")]
    [InlineData(MaintenanceError.BackupFailed, "backup")]
    [InlineData(MaintenanceError.BackupNotConfirmed, "backup")]
    [InlineData(MaintenanceError.MigrationFailed, "backup,migrate")]
    public async Task StopsStartupOnFailure(MaintenanceError error, string expected)
    {
        // Arrange
        Operations operations = new() { Exists = true, Pending = true, Failure = error };
        await using ServiceProvider services = BuildServices(operations);
        IHostedService startup = services.GetRequiredService<IHostedService>();

        // Act
        Exception? failure = await Record.ExceptionAsync(() => startup.StartAsync(TestContext.Current.CancellationToken));

        // Assert
        MaintenanceException safe = Assert.IsType<MaintenanceException>(failure);
        Assert.Equal(error, safe.Code);
        Assert.Null(safe.InnerException);
        Assert.DoesNotContain("provider-secret", safe.ToString());
        Assert.Empty(operations.Messages);
        Assert.Equal(expected, string.Join(",", operations.Steps));
    }

    /// <summary>Предварительная отмена предотвращает все обращения к проверке версии и миграциям.</summary>
    [Fact]
    public async Task CancellationPreventsStartup()
    {
        // Arrange
        Operations operations = new();
        await using ServiceProvider services = BuildServices(operations);
        IHostedService startup = services.GetRequiredService<IHostedService>();
        CancellationToken cancelled = new(true);

        // Act
        Exception? error = await Record.ExceptionAsync(() => startup.StartAsync(cancelled));
        await startup.StopAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<OperationCanceledException>(error);
        Assert.Empty(operations.Steps);
    }

    /// <summary>Сбой проверки версии останавливает запуск без раскрытия внутренних сообщений.</summary>
    [Theory]
    [InlineData(true, "Проверьте доступ")]
    [InlineData(false, "Подготовка PostgreSQL не завершена")]
    public async Task HidesDetectionFailure(bool postgres, string expected)
    {
        // Arrange
        Operations operations = new();
        Exception cause = new IOException("fixture-private");

        if (postgres)
        {
            cause = new PostgresException("fixture-private", "ERROR", "ERROR", "28000");
        }

        await using ServiceProvider services = BuildServices(operations, cause);
        IHostedService startup = services.GetRequiredService<IHostedService>();

        // Act
        Exception? error = await Record.ExceptionAsync(() => startup.StartAsync(TestContext.Current.CancellationToken));

        // Assert
        Assert.Contains(expected, Assert.IsType<InvalidOperationException>(error).Message);
        Assert.DoesNotContain("fixture-private", error.ToString());
        Assert.Empty(operations.Steps);
    }

    /// <summary>Явное решение администратора о проверке TLS не переопределяется.</summary>
    [Fact]
    public void KeepsExplicitConnectionSettings()
    {
        // Arrange
        string input = CONNECTION + ";SSL Mode=VerifyFull";

        // Act
        NpgsqlConnectionStringBuilder settings = new(PostgreSqlConnection.Configure(input));

        // Assert
        Assert.Equal(SslMode.VerifyFull, settings.SslMode);
    }

    /// <summary>Не допускает сохранения резервной копии в публичной части приложения.</summary>
    [Theory]
    [InlineData("wwwroot/data")]
    [InlineData("Backups/../wwwroot")]
    [InlineData(" ")]
    public void RejectsPublicBackupDirectory(string path)
    {
        // Arrange
        DatabaseMaintenanceOptions settings = new()
        {
            BackupDirectory = path
        };

        // Act
        Exception? failure = Record.Exception(() => settings.ResolveDirectory(AppContext.BaseDirectory));

        // Assert
        Assert.IsType<InvalidOperationException>(failure);
    }

    /// <summary>Использует только параметры теста и существующий каталог сборки. Хост не запускается.</summary>
    private static ServiceProvider BuildServices(Operations? operations = null, Exception? detectionFailure = null)
    {
        Dictionary<string, string?> values = new()
        {
            ["ConnectionStrings:PostgreSQL"] = CONNECTION,
            ["DatabaseMaintenance:BackupDirectory"] = "."
        };
        IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        ServiceCollection services = new();
        services.AddLogging();
        services.AddStorage(config, AppContext.BaseDirectory);
        services.RemoveAll<IPostgresTools>();
        services.AddSingleton<IPostgresTools>(new FakeTools(detectionFailure));
        if (operations is not null)
        {
            services.RemoveAll<IDatabaseMaintenanceProvider<TimelineContext>>();
            services.RemoveAll<IRelationalMigrationOperations<TimelineContext>>();
            services.AddSingleton<IDatabaseMaintenanceProvider<TimelineContext>>(operations);
            services.AddSingleton<IRelationalMigrationOperations<TimelineContext>>(operations);
            services.AddSingleton<ILogger<DatabaseStartupInitializer>>(operations);
        }

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    /// <summary>Исключает любые обращения к Npgsql и клиентским утилитам при проверках DI.</summary>
    private class FakeTools(Exception? failure) : IPostgresTools
    {
        /// <inheritdoc />
        public Task<DumpOptions> DetectAsync(string directory, CancellationToken ct)
        {
            if (failure is not null)
            {
                throw failure;
            }

            DumpOptions options = new(Path.Combine(directory, "unused"), directory, "18", TimeSpan.FromSeconds(30));
            return Task.FromResult(options);
        }
    }

    /// <summary>Версии без поддержки в адаптере EFCoreLibrary останавливают запуск до поиска утилиты.</summary>
    [Fact]
    public void RejectsUnsupportedServer()
    {
        // Arrange
        const int VERSION = 9;

        // Act
        MaintenanceException failure = Assert.Throws<MaintenanceException>(() => PostgresTools.Candidates(VERSION).ToArray());

        // Assert
        Assert.Equal(MaintenanceError.UnsupportedCapability, failure.Code);
    }

    /// <summary>Проверяет подбор системного пути для разных версий без обращения к файловой системе.</summary>
    [Theory]
    [InlineData(16)]
    [InlineData(18)]
    public void SelectsVersionedDumpLocations(int major)
    {
        // Arrange
        string version = major.ToString();

        // Act
        string[] candidates = PostgresTools.Candidates(major).ToArray();

        // Assert
        Assert.All(candidates, path => Assert.True(Path.IsPathFullyQualified(path)));
        Assert.Contains(candidates, path => path.Contains(version) && path.Contains("pg_dump"));
    }

    /// <summary>Сценарий без реального сетевого доступа, файлов резервирования и процессов.</summary>
    private class Operations : IDatabaseMaintenanceProvider<TimelineContext>,
        IRelationalMigrationOperations<TimelineContext>, IAsyncDisposable, ILogger<DatabaseStartupInitializer>
    {
        public bool Exists { get; set; }
        public bool Pending { get; set; }
        public MaintenanceError? Failure { get; init; }
        public List<string> Steps { get; } = [];
        public List<string> Messages { get; } = [];
        public DatabaseMaintenanceCapabilities Capabilities { get; } = new("postgresql", "custom", "test", true, false);
        public string ProviderName => "Npgsql.EntityFrameworkCore.PostgreSQL";
        public DbConnection Connection => throw new InvalidOperationException("В тесте нет подключения.");
        public bool HasTransaction => false;

        /// <inheritdoc />
        public Task<DatabaseInspection> InspectAsync(MaintenanceBudget budget)
        {
            if (Failure is MaintenanceError.AuthenticationFailed or MaintenanceError.PermissionDenied
                or MaintenanceError.ConnectionFailed or MaintenanceError.UnsupportedCapability)
            {
                throw new MaintenanceException(Failure.Value, null, new Exception("provider-secret"));
            }

            return Task.FromResult(new DatabaseInspection(Exists, "fixture", []));
        }

        /// <inheritdoc />
        public Task CreateAsync(MaintenanceBudget budget)
        {
            Steps.Add("create");
            Exists = true;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<DatabaseBackupReceipt> BackupAsync(Guid operationId, string targetIdentity, MaintenanceBudget budget)
        {
            Steps.Add("backup");
            if (Failure == MaintenanceError.BackupFailed)
            {
                throw new MaintenanceException(MaintenanceError.BackupFailed);
            }

            if (Failure == MaintenanceError.BackupNotConfirmed)
            {
                operationId = Guid.Empty;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            LocalBackupArtifact artifact = new(Path.Combine(AppContext.BaseDirectory, "fake.dump"), 1, new string('A', 64));
            DatabaseBackupReceipt receipt = new(operationId, targetIdentity, now, now, artifact,
                Capabilities.Provider, Capabilities.Format, Capabilities.Scope);
            return Task.FromResult(receipt);
        }

        /// <inheritdoc />
        public Task<IAsyncDisposable> PinAsync(CancellationToken ct)
        {
            return Task.FromResult<IAsyncDisposable>(this);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<string>> PendingAsync(CancellationToken ct)
        {
            if (Pending)
            {
                return Task.FromResult<IReadOnlyList<string>>(["InitialTimeline", "AddProjectCatalog"]);
            }

            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        /// <inheritdoc />
        public Task MigrateAsync(CancellationToken ct)
        {
            Steps.Add("migrate");
            if (Failure == MaintenanceError.MigrationFailed)
            {
                throw new MaintenanceException(MaintenanceError.MigrationFailed);
            }

            Pending = false;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }

        /// <inheritdoc />
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            return null;
        }

        /// <inheritdoc />
        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        /// <inheritdoc />
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }
}
