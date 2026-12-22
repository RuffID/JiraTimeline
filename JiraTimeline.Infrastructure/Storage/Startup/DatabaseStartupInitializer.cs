using EFCoreLibrary.Abstractions.Database;
using EFCoreLibrary.Maintenance.Abstractions;
using EFCoreLibrary.Maintenance.Errors;
using EFCoreLibrary.Maintenance.Models;
using Microsoft.EntityFrameworkCore;

namespace JiraTimeline.Infrastructure.Storage.Startup;

/// <summary>Проверяет модель и подготавливает PostgreSQL в отдельной области запуска.</summary>
public class DatabaseStartupInitializer(
    IAppDbContext<TimelineContext> context,
    IDatabaseMaintenance<TimelineContext> maintenance,
    ILogger<DatabaseStartupInitializer> logger)
{
    private static readonly TimeSpan MaintenanceTimeout = TimeSpan.FromMinutes(5);

    /// <summary>Не допускает работы сайта с моделью без соответствующей миграции.</summary>
    public async Task InitializeAsync(CancellationToken ct)
    {
        if (context.Database.HasPendingModelChanges())
        {
            logger.LogCritical("Модель TimelineContext изменена без миграции.");
            throw new MaintenanceException(MaintenanceError.Configuration);
        }

        DatabaseMaintenanceResult result = await PrepareDatabaseAsync(ct);
        logger.LogInformation(
            "Подготовка PostgreSQL завершена. Результат {Outcome}, применено миграций {Count} {Migrations}, резервная копия {Backup}",
            result.Outcome, result.AppliedMigrations.Count, result.AppliedMigrations, result.Backup is not null);
    }

    /// <summary>Ошибка входа, проверки сервера или резервирования не разрешает создание БД.</summary>
    private async Task<DatabaseMaintenanceResult> PrepareDatabaseAsync(CancellationToken ct)
    {
        try
        {
            return await maintenance.UpdateExistingAsync(MaintenanceTimeout, ct);
        }
        catch (MaintenanceException failure) when (failure.Code == MaintenanceError.DatabaseMissing)
        {
            logger.LogInformation("PostgreSQL подтвердил отсутствие базы. Начато создание.");
            return await maintenance.InitializeNewAsync(MaintenanceTimeout, ct);
        }
    }
}
