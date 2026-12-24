using EFCoreLibrary.Extensions;
using EFCoreLibrary.Maintenance.Abstractions;
using EFCoreLibrary.Maintenance.Extensions;
using EFCoreLibrary.Maintenance.PostgreSql.Providers;
using JiraTimeline.Application;
using JiraTimeline.Application.Publishing;
using JiraTimeline.Infrastructure.Storage.Startup;
using JiraTimeline.Infrastructure.Storage.UnitOfWork;
using Microsoft.EntityFrameworkCore;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Регистрирует PostgreSQL и обслуживание для единой сессии EFCoreLibrary.</summary>
public static class StorageRegistration
{
    /// <summary>Связывает контракты чтения и записи с текущей областью DI.</summary>
    public static void AddPostgreSql(this IServiceCollection services, string connection, string directory)
    {
        string configured = PostgreSqlConnection.Configure(connection);
        services.AddDbContext<TimelineContext>(options => options.UseNpgsql(configured));
        services.AddEfCoreContext<TimelineContext, TimelineContext>();
        services.AddEfCoreBaseRepositories<TimelineContext>();

        services.AddScoped<ISiteRegistry, SiteRegistry>();
        services.AddScoped<IUnitOfWorkScope, TimelineUnitOfWork>();
        services.AddScoped<IssueDeltaWriter>();
        services.AddScoped<IReportWriter, ReportWriter>();
        services.AddScoped<IProfileWriter, ProfileWriter>();
        services.AddScoped<CatalogReader>();
        services.AddScoped<IReportQueries, ReportStore>();
        services.AddScoped<IDetailStore, DetailStore>();
        services.AddScoped<ICommentRepository, CommentCache>();
        services.AddScoped<IScheduleStore, ScheduleStore>();
        services.AddScoped<IWebhookStore, WebhookInbox>();
        services.AddScoped<IIconStore, IconStore>();
        services.AddScoped<IImageIndex, ImageIndex>();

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
    }
}
