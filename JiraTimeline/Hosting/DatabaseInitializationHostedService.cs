using EFCoreLibrary.Maintenance.Errors;
using JiraTimeline.Infrastructure.Storage.Startup;
using Npgsql;

namespace JiraTimeline.Hosting;

/// <summary>Блокирует запуск обработчика Jira и HTTP до готовности схемы.</summary>
public class DatabaseInitializationHostedService(
    IServiceScopeFactory scopes,
    ILogger<DatabaseInitializationHostedService> logger) : IHostedService
{
    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using AsyncServiceScope scope = scopes.CreateAsyncScope();

            MaintenanceRuntime runtime = scope.ServiceProvider.GetRequiredService<MaintenanceRuntime>();
            await runtime.PrepareAsync(cancellationToken);
            DatabaseStartupInitializer initializer = scope.ServiceProvider.GetRequiredService<DatabaseStartupInitializer>();
            await initializer.InitializeAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (PostgresException failure)
        {
            logger.LogCritical("PostgreSQL отклонил проверку версии. SQLSTATE {State}", failure.SqlState);
            throw new InvalidOperationException("Проверьте доступ к PostgreSQL в конфигурации сайта.");
        }
        catch (MaintenanceException failure)
        {
            logger.LogCritical("Запуск остановлен при подготовке PostgreSQL. Код {Code}, исходная ошибка {PrimaryError}",
                failure.Code, failure.PrimaryError);
            // Хост повторно журналирует исключение запуска. Не передаём ему внутренние сообщения провайдера.
            throw new MaintenanceException(failure.Code, failure.PrimaryError);
        }
        catch (Exception failure)
        {
            logger.LogCritical("Не удалось подготовить PostgreSQL. Тип ошибки {Kind}", failure.GetType().Name);
            throw new InvalidOperationException("Подготовка PostgreSQL не завершена. Проверьте конфигурацию и журнал.");
        }
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
